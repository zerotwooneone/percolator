using System.Collections.Concurrent;
using Percolator.Domain.Channels.ValueObjects;

namespace Percolator.Apps.Chat.Features.Messaging;

/// <summary>
/// Process-wide bounded last-write-wins state for direct-channel expiration timer updates.
/// Payload handlers are resolved in per-envelope DI scopes, so instance-local state cannot
/// correlate updates across messages.
/// </summary>
internal static class ExpirationTimerLwwState
{
    private const int Capacity = 10_000;

    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<ChannelId, ulong> LastAppliedByChannel = new();
    private static readonly Queue<ChannelId> InsertionOrder = new();

    public static void RecordLocal(ChannelId channelId, ulong timestampUnixMs)
    {
        lock (Gate)
        {
            Upsert(channelId, timestampUnixMs);
        }
    }

    public static bool TryRecordInbound(ChannelId channelId, ulong timestampUnixMs)
    {
        lock (Gate)
        {
            if (LastAppliedByChannel.TryGetValue(channelId, out var lastApplied) &&
                timestampUnixMs <= lastApplied)
            {
                return false;
            }

            Upsert(channelId, timestampUnixMs);
            return true;
        }
    }

    private static void Upsert(ChannelId channelId, ulong timestampUnixMs)
    {
        if (!LastAppliedByChannel.ContainsKey(channelId))
        {
            InsertionOrder.Enqueue(channelId);
        }

        LastAppliedByChannel[channelId] = timestampUnixMs;

        while (LastAppliedByChannel.Count > Capacity && InsertionOrder.Count > 0)
        {
            var oldest = InsertionOrder.Dequeue();
            LastAppliedByChannel.TryRemove(oldest, out _);
        }
    }
}
