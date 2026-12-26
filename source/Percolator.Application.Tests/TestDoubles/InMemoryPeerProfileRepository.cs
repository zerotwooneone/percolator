using System.Collections.Concurrent;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryPeerProfileRepository : IPeerProfileRepository
{
    private readonly ConcurrentDictionary<(PublicIdentityId Owner, PublicIdentityId Peer), PeerProfileRecord> _records = new();
    private readonly ConcurrentDictionary<(PublicIdentityId Owner, PublicIdentityId Peer), List<PeerProfileSourceSnapshot>> _snapshots = new();
    private readonly object _lock = new();

    public Task SaveAsync(PeerProfileRecord record, CancellationToken ct = default)
    {
        _records[(record.OwnerIdentityId, record.PeerId)] = record;
        return Task.CompletedTask;
    }

    public Task<PeerProfileRecord?> GetByPeerIdAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        _records.TryGetValue((ownerIdentityId, peerId), out var record);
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
            if (_records.TryGetValue((ownerIdentityId, peerId), out var record))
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
