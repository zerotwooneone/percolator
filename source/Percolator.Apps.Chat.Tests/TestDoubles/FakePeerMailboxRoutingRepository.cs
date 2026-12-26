using Percolator.Domain.Delivery.ValueObjects;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

/// <summary>
/// In-memory peer mailbox routing store; returns no routes so lookups behave as if no relay route exists.
/// </summary>
public sealed class FakePeerMailboxRoutingRepository : IPeerMailboxRoutingRepository
{
    private readonly Dictionary<(PublicIdentityId, PublicIdentityId, PublicIdentityId), PeerMailboxRoutingCapability> _routes = new();

    public Task SaveAsync(PeerMailboxRoutingCapability capability, CancellationToken ct = default)
    {
        _routes[(capability.LocalOwnerIdentityId, capability.PeerIdentityId, capability.RelayIdentityId)] = capability;
        return Task.CompletedTask;
    }

    public Task<PeerMailboxRoutingCapability?> GetByPeerIdAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        PeerMailboxRoutingCapability? result = _routes.Values
            .Where(r => r.LocalOwnerIdentityId == localOwnerId && r.PeerIdentityId == peerId)
            .FirstOrDefault();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<PeerMailboxRoutingCapability>> GetRoutesForPeerAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        IReadOnlyList<PeerMailboxRoutingCapability> result = _routes.Values
            .Where(r => r.LocalOwnerIdentityId == localOwnerId && r.PeerIdentityId == peerId)
            .ToList();
        return Task.FromResult(result);
    }

    public Task<PeerMailboxRoutingCapability?> GetBestRouteAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        PeerMailboxRoutingCapability? result = _routes.Values
            .Where(r => r.LocalOwnerIdentityId == localOwnerId && r.PeerIdentityId == peerId)
            .FirstOrDefault(c => c.IsAvailable(nowUtc));
        return Task.FromResult(result);
    }

    public Task RecordBackpressureAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, PublicIdentityId relayIdentityId, TimeSpan retryAfter, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public Task RecordSuccessAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, PublicIdentityId relayIdentityId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }
}
