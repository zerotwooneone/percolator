namespace Percolator.Simulator.Features.Nodes;

using System.Collections.Generic;
using Percolator.Domain.Identities;

/// <summary>
/// Bounded LRU cache of decoded peer avatar PNG bytes for one persona. Keyed by peer and
/// guarded by profile revision so a newer profile never serves stale bytes. Caches hits
/// only — misses are not cached, so a blob that lands after a transient miss still resolves
/// on the next refresh within the same revision.
/// </summary>
internal sealed class PersonaAvatarPngCache
{
    private const int MaxEntries = 64;

    private readonly object _lock = new();
    private readonly Dictionary<PublicIdentityId, Entry> _entries = new();
    private readonly LinkedList<PublicIdentityId> _mru = new();

    private sealed record Entry(uint Revision, byte[]? Png, LinkedListNode<PublicIdentityId> Node);

    public bool TryGet(PublicIdentityId peerId, uint revision, out byte[]? png)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(peerId, out var entry) && entry.Revision == revision)
            {
                _mru.Remove(entry.Node);
                _mru.AddFirst(entry.Node);
                png = entry.Png;
                return true;
            }

            png = null;
            return false;
        }
    }

    public void Set(PublicIdentityId peerId, uint revision, byte[]? png)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(peerId, out var existing))
            {
                _mru.Remove(existing.Node);
            }

            var node = _mru.AddFirst(peerId);
            _entries[peerId] = new Entry(revision, png, node);

            while (_entries.Count > MaxEntries && _mru.Last is { } tail)
            {
                _entries.Remove(tail.Value);
                _mru.RemoveLast();
            }
        }
    }
}
