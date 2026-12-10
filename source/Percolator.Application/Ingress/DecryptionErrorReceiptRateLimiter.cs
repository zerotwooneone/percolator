namespace Percolator.Application.Ingress;

using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// In-memory fixed TTL limiter for best-effort decryption-error receipts.
/// </summary>
public sealed class DecryptionErrorReceiptRateLimiter
{
    public static readonly TimeSpan ReceiptTtl = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly Dictionary<(PublicIdentityId PeerId, ChannelId ChannelId), DateTimeOffset> _lastSentAtUtc = [];
    private readonly IDateTimeProvider _timeProvider;

    public DecryptionErrorReceiptRateLimiter(IDateTimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public bool TryAcquire(PublicIdentityId peerId, ChannelId channelId)
    {
        var now = _timeProvider.UtcNow;
        var key = (peerId, channelId);

        lock (_gate)
        {
            if (_lastSentAtUtc.TryGetValue(key, out var lastSentAtUtc) &&
                now - lastSentAtUtc < ReceiptTtl)
            {
                return false;
            }

            _lastSentAtUtc[key] = now;
            return true;
        }
    }
}
