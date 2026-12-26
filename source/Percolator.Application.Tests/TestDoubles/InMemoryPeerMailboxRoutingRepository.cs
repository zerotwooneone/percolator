using System.Collections.Concurrent;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryPeerMailboxRoutingRepository : IPeerMailboxRoutingRepository
{
    private readonly ConcurrentDictionary<(PublicIdentityId, PublicIdentityId, PublicIdentityId), PeerMailboxRoutingCapability> _routes = new();

    public Task SaveAsync(PeerMailboxRoutingCapability capability, CancellationToken ct = default)
    {
        _routes[(capability.LocalOwnerIdentityId, capability.PeerIdentityId, capability.RelayIdentityId)] = capability;
        return Task.CompletedTask;
    }

    public Task<PeerMailboxRoutingCapability?> GetByPeerIdAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        var capability = _routes.Values
            .Where(r => r.LocalOwnerIdentityId == localOwnerId && r.PeerIdentityId == peerId)
            .OrderByDescending(r => r.LastObservedAtUtc)
            .FirstOrDefault();
        return Task.FromResult(capability);
    }

    public Task<IReadOnlyList<PeerMailboxRoutingCapability>> GetRoutesForPeerAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        IReadOnlyList<PeerMailboxRoutingCapability> list = _routes.Values
            .Where(r => r.LocalOwnerIdentityId == localOwnerId && r.PeerIdentityId == peerId)
            .OrderByDescending(r => r.LastObservedAtUtc)
            .ToList();
        return Task.FromResult(list);
    }

    public Task<PeerMailboxRoutingCapability?> GetBestRouteAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var capability = _routes.Values
            .Where(r => r.LocalOwnerIdentityId == localOwnerId && r.PeerIdentityId == peerId && r.IsAvailable(nowUtc))
            .OrderByDescending(r => r.LastSuccessAtUtc)
            .ThenByDescending(r => r.LastObservedAtUtc)
            .FirstOrDefault();
        return Task.FromResult(capability);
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
