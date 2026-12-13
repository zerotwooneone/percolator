using System.Collections.Concurrent;
using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Messaging;

/// <summary>
/// Process-wide bounded last-write-wins state for direct-channel expiration timer updates.
/// Payload handlers are resolved in per-envelope DI scopes, so instance-local state cannot
/// correlate updates across messages. Entries are scoped by local owner identity as well as
/// channel so co-resident personas using the same deterministic direct-channel ID do not
/// suppress one another's updates.
/// </summary>
internal static class ExpirationTimerLwwState
{
    private const int Capacity = 10_000;

    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<LwwKey, ulong> LastAppliedByChannel = new();
    private static readonly Queue<LwwKey> InsertionOrder = new();

    private readonly record struct LwwKey(PublicIdentityId OwnerIdentityId, ChannelId ChannelId);

    public static void RecordLocal(PublicIdentityId ownerIdentityId, ChannelId channelId, ulong timestampUnixMs)
    {
        lock (Gate)
        {
            Upsert(new LwwKey(ownerIdentityId, channelId), timestampUnixMs);
        }
    }

    public static bool TryRecordInbound(PublicIdentityId ownerIdentityId, ChannelId channelId, ulong timestampUnixMs)
    {
        var key = new LwwKey(ownerIdentityId, channelId);
        lock (Gate)
        {
            if (LastAppliedByChannel.TryGetValue(key, out var lastApplied) &&
                timestampUnixMs <= lastApplied)
            {
                return false;
            }

            Upsert(key, timestampUnixMs);
            return true;
        }
    }

    private static void Upsert(LwwKey key, ulong timestampUnixMs)
    {
        if (!LastAppliedByChannel.ContainsKey(key))
        {
            InsertionOrder.Enqueue(key);
        }

        LastAppliedByChannel[key] = timestampUnixMs;

        while (LastAppliedByChannel.Count > Capacity && InsertionOrder.Count > 0)
        {
            var oldest = InsertionOrder.Dequeue();
            LastAppliedByChannel.TryRemove(oldest, out _);
        }
    }
}
