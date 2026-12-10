using Percolator.Application.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Handshake;

/// <summary>
/// Bounded in-memory replay guard for handshake invitations. Keys are scoped to the
/// claimed sender identity because one-time-prekey-less handshakes otherwise have no
/// server-side single-use token preventing replays.
/// </summary>
public sealed class MemoryHandshakeReplayFilter : IHandshakeReplayFilter
{
    public const int DefaultCapacity = 10_000;
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromDays(7);

    private readonly object _gate = new();
    private readonly Dictionary<ReplayKey, LinkedListNode<ReplayEntry>> _entries = new();
    private readonly LinkedList<ReplayEntry> _lruOrder = new();
    private readonly int _capacity;
    private readonly TimeSpan _ttl;

    public MemoryHandshakeReplayFilter(int capacity = DefaultCapacity, TimeSpan? ttl = null)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Replay capacity must be positive.");
        }

        _capacity = capacity;
        _ttl = ttl ?? DefaultTtl;
    }

    public bool TryRecordAndValidate(
        PublicIdentityId senderIdentityId,
        DhPublicKey initiatorEphemeralKey,
        DateTimeOffset receivedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(initiatorEphemeralKey);

        lock (_gate)
        {
            PruneExpired(receivedAtUtc);

            var key = new ReplayKey(senderIdentityId, initiatorEphemeralKey);
            if (_entries.ContainsKey(key))
            {
                return false;
            }

            while (_entries.Count >= _capacity && _lruOrder.First != null)
            {
                var oldest = _lruOrder.First;
                _entries.Remove(oldest.Value.Key);
                _lruOrder.RemoveFirst();
            }

            var entry = new ReplayEntry(key, receivedAtUtc);
            var node = _lruOrder.AddLast(entry);
            _entries.Add(key, node);
            return true;
        }
    }

    private void PruneExpired(DateTimeOffset now)
    {
        var threshold = now - _ttl;
        var node = _lruOrder.First;
        while (node != null)
        {
            var next = node.Next;
            if (node.Value.RecordedAtUtc < threshold)
            {
                _entries.Remove(node.Value.Key);
                _lruOrder.Remove(node);
            }

            node = next;
        }
    }

    private readonly record struct ReplayKey(PublicIdentityId SenderIdentityId, DhPublicKey InitiatorEphemeralKey);

    private sealed record ReplayEntry(ReplayKey Key, DateTimeOffset RecordedAtUtc);
}
