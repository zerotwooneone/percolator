using System.Collections.Concurrent;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

public sealed class InMemoryPeerProfileRepository : IPeerProfileRepository
{
    private readonly ConcurrentDictionary<(PublicIdentityId Owner, PublicIdentityId Peer), PeerProfileRecord> _profiles = new();
    private readonly ConcurrentDictionary<(PublicIdentityId Owner, PublicIdentityId Peer), List<PeerProfileSourceSnapshot>> _snapshots = new();
    private readonly object _lock = new();

    public Task SaveAsync(PeerProfileRecord record, CancellationToken ct = default)
    {
        _profiles[(record.OwnerIdentityId, record.PeerId)] = record;
        return Task.CompletedTask;
    }

    public Task<PeerProfileRecord?> GetByPeerIdAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        _profiles.TryGetValue((ownerIdentityId, peerId), out var record);
        return Task.FromResult(record);
    }

    public Task<IReadOnlyDictionary<PublicIdentityId, PeerProfileRecord>> GetByPeerIdsAsync(
        PublicIdentityId ownerIdentityId,
        IReadOnlyCollection<PublicIdentityId> peerIds,
        CancellationToken ct = default)
    {
        var result = new Dictionary<PublicIdentityId, PeerProfileRecord>();
        foreach (var peerId in peerIds)
        {
            if (_profiles.TryGetValue((ownerIdentityId, peerId), out var record))
            {
                result[peerId] = record;
            }
        }
        return Task.FromResult<IReadOnlyDictionary<PublicIdentityId, PeerProfileRecord>>(result);
    }

    public Task SaveSourceSnapshotAsync(PeerProfileSourceSnapshot snapshot, int maxSnapshotsPerPeer = 5, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_lock)
        {
            var list = _snapshots.GetOrAdd((snapshot.OwnerIdentityId, snapshot.PeerId), _ => new List<PeerProfileSourceSnapshot>());
            var existingIndex = list.FindIndex(s => s.SourceEndpoint == snapshot.SourceEndpoint);
            if (existingIndex >= 0)
            {
                list[existingIndex] = snapshot;
            }
            else
            {
                list.Add(snapshot);
                if (list.Count > maxSnapshotsPerPeer)
                {
                    list.Sort((a, b) => a.LastObservedAtUtc.CompareTo(b.LastObservedAtUtc));
                    while (list.Count > maxSnapshotsPerPeer)
                    {
                        list.RemoveAt(0);
                    }
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PeerProfileSourceSnapshot>> GetSourceSnapshotsAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_snapshots.TryGetValue((ownerIdentityId, peerId), out var list))
            {
                return Task.FromResult<IReadOnlyList<PeerProfileSourceSnapshot>>(list.ToList());
            }

            return Task.FromResult<IReadOnlyList<PeerProfileSourceSnapshot>>(Array.Empty<PeerProfileSourceSnapshot>());
        }
    }
}

public sealed class InMemoryPeerMailboxRoutingRepository : IPeerMailboxRoutingRepository
{
    private const int MaxRoutesPerPeer = 5;
    private readonly ConcurrentDictionary<(PublicIdentityId, PublicIdentityId, PublicIdentityId), List<PeerMailboxRoutingCapability>> _peerRoutes = new();
    private readonly object _lock = new();

    public Task SaveAsync(PeerMailboxRoutingCapability capability, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(capability);

        lock (_lock)
        {
            var routes = _peerRoutes.GetOrAdd(
                (capability.LocalOwnerIdentityId, capability.PeerIdentityId, capability.RelayIdentityId),
                _ => new List<PeerMailboxRoutingCapability>());

            routes.Clear();
            routes.Add(capability);
        }

        return Task.CompletedTask;
    }

    public Task<PeerMailboxRoutingCapability?> GetByPeerIdAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var routes = _peerRoutes
                .Where(kv => kv.Key.Item1 == localOwnerId && kv.Key.Item2 == peerId)
                .SelectMany(kv => kv.Value)
                .OrderByDescending(r => r.LastSuccessAtUtc ?? r.LastObservedAtUtc)
                .ToList();
            return Task.FromResult(routes.FirstOrDefault());
        }
    }

    public Task<IReadOnlyList<PeerMailboxRoutingCapability>> GetRoutesForPeerAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var routes = _peerRoutes
                .Where(kv => kv.Key.Item1 == localOwnerId && kv.Key.Item2 == peerId)
                .SelectMany(kv => kv.Value)
                .ToList();
            return Task.FromResult<IReadOnlyList<PeerMailboxRoutingCapability>>(routes);
        }
    }

    public Task<PeerMailboxRoutingCapability?> GetBestRouteAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        lock (_lock)
        {
            var best = _peerRoutes
                .Where(kv => kv.Key.Item1 == localOwnerId && kv.Key.Item2 == peerId)
                .SelectMany(kv => kv.Value)
                .Where(r => r.IsAvailable(nowUtc))
                .OrderByDescending(r => r.LastSuccessAtUtc ?? r.LastObservedAtUtc)
                .FirstOrDefault();

            return Task.FromResult(best);
        }
    }

    public Task RecordBackpressureAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, PublicIdentityId relayIdentityId, TimeSpan retryAfter, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_peerRoutes.TryGetValue((localOwnerId, peerId, relayIdentityId), out var routes) && routes.Count > 0)
            {
                routes[0] = routes[0] with
                {
                    BackpressureCooldownUntilUtc = nowUtc.Add(retryAfter)
                };
            }
        }

        return Task.CompletedTask;
    }

    public Task RecordSuccessAsync(PublicIdentityId localOwnerId, PublicIdentityId peerId, PublicIdentityId relayIdentityId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_peerRoutes.TryGetValue((localOwnerId, peerId, relayIdentityId), out var routes) && routes.Count > 0)
            {
                routes[0] = routes[0] with
                {
                    LastSuccessAtUtc = nowUtc,
                    BackpressureCooldownUntilUtc = null
                };
            }
        }

        return Task.CompletedTask;
    }
}
