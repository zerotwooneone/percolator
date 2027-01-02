namespace Percolator.Application.Ingress;

using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// In-memory fixed TTL limiter for responder share-backs on fresh peer initiations.
/// Bounds both the silent liveness-oracle surface (an active contact probing
/// reachability via silent PreKey handshakes) and the amplification cost of a
/// buggy/malicious peer forcing repeated account-level outbound fan-out.
/// </summary>
public sealed class ShareBackRateLimiter
{
    public static readonly TimeSpan ShareBackTtl = TimeSpan.FromMinutes(5);

    private readonly object _gate = new();
    private readonly Dictionary<(PublicIdentityId LocalId, PublicIdentityId PeerId), DateTimeOffset> _lastSentAtUtc = [];
    private readonly IDateTimeProvider _timeProvider;

    public ShareBackRateLimiter(IDateTimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public bool TryAcquire(PublicIdentityId localId, PublicIdentityId peerId)
    {
        var now = _timeProvider.UtcNow;
        var key = (localId, peerId);

        lock (_gate)
        {
            if (_lastSentAtUtc.TryGetValue(key, out var lastSentAtUtc) &&
                now - lastSentAtUtc < ShareBackTtl)
            {
                return false;
            }

            _lastSentAtUtc[key] = now;
            return true;
        }
    }
}
