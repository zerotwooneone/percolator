namespace Percolator.Application.Delivery;

using System.Collections.Concurrent;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;

public sealed class InMemoryDeliveryCertificateStore : IDeliveryCertificateStore
{
    private readonly ConcurrentDictionary<CacheKey, CachedDeliveryCertificate> _entries = new();
    private readonly IDateTimeProvider _timeProvider;

    public InMemoryDeliveryCertificateStore(IDateTimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public bool TryGet(
        RelayEndpoint endpoint,
        RelayDeviceAccountId accountId,
        out CachedDeliveryCertificate? entry)
    {
        var key = new CacheKey(endpoint, accountId);
        if (_entries.TryGetValue(key, out var cached))
        {
            if (cached.ExpiresAtUtc > _timeProvider.UtcNow)
            {
                entry = cached;
                return true;
            }

            _entries.TryRemove(key, out _);
        }

        entry = null;
        return false;
    }

    public void Set(
        RelayEndpoint endpoint,
        RelayDeviceAccountId accountId,
        CachedDeliveryCertificate entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entries[new CacheKey(endpoint, accountId)] = entry;
    }

    public void Remove(RelayEndpoint endpoint, RelayDeviceAccountId accountId)
    {
        _entries.TryRemove(new CacheKey(endpoint, accountId), out _);
    }

    private readonly record struct CacheKey(RelayEndpoint Endpoint, RelayDeviceAccountId AccountId);
}
