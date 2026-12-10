namespace Percolator.Application.Delivery;

using System.Collections.Concurrent;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Lazily obtains and refreshes relay delivery certificates. Certificates are cached for
/// 24 hours and proactively refreshed once fewer than six hours of cache lifetime remain.
/// </summary>
public sealed class DeliveryCertificateProvider
{
    public static readonly TimeSpan CertificateTtl = TimeSpan.FromHours(24);
    public static readonly TimeSpan RefreshWindow = TimeSpan.FromHours(6);

    private readonly IRelayDeliveryCertificateClient _client;
    private readonly IDeliveryCertificateStore _store;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ConcurrentDictionary<CacheKey, SemaphoreSlim> _keyLocks = new();

    public DeliveryCertificateProvider(
        IRelayDeliveryCertificateClient client,
        IDeliveryCertificateStore store,
        IDateTimeProvider timeProvider)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<DomainResult<SenderCertificateBytes>> GetOrRefreshAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId accountId,
        DrainToken drainToken,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(drainToken);

        var key = new CacheKey(endpoint, accountId);
        var keyLock = _keyLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await keyLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.UtcNow;
            if (_store.TryGet(endpoint, accountId, out var cached) &&
                cached != null &&
                cached.ExpiresAtUtc - now >= RefreshWindow)
            {
                return DomainResult<SenderCertificateBytes>.Success(cached.Certificate);
            }

            var fetched = await _client.GetDeliveryCertificateAsync(endpoint, accountId, drainToken, ct).ConfigureAwait(false);
            if (fetched.IsFailure)
            {
                if (cached != null && cached.ExpiresAtUtc > now)
                {
                    return DomainResult<SenderCertificateBytes>.Success(cached.Certificate);
                }

                return DomainResult<SenderCertificateBytes>.Failure(fetched.Error!);
            }

            now = _timeProvider.UtcNow;
            var entry = new CachedDeliveryCertificate(fetched.Value!, now, now.Add(CertificateTtl));
            _store.Set(endpoint, accountId, entry);
            return DomainResult<SenderCertificateBytes>.Success(entry.Certificate);
        }
        finally
        {
            keyLock.Release();
        }
    }

    private readonly record struct CacheKey(RelayEndpoint Endpoint, RelayDeviceAccountId AccountId);
}
