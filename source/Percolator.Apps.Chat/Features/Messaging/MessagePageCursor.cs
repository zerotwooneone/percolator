using Percolator.Domain.Channels.ValueObjects;

namespace Percolator.Apps.Chat.Features.Messaging;

/// <summary>
/// Opaque backward-pagination cursor for the chat timeline. Encapsulates the composite
/// ordering key (timeline sort timestamp + payload id tie-breaker) so callers cannot
/// construct malformed cursors from a naked timestamp — same-millisecond bursts page
/// deterministically.
/// </summary>
public readonly record struct MessagePageCursor
{
    public ulong SortKeyUnixMs { get; }
    public PayloadId TieBreaker { get; }

    private MessagePageCursor(ulong sortKeyUnixMs, PayloadId tieBreaker)
    {
        SortKeyUnixMs = sortKeyUnixMs;
        TieBreaker = tieBreaker;
    }

    public static MessagePageCursor Create(ulong sortKeyUnixMs, PayloadId tieBreaker) =>
        new(sortKeyUnixMs, tieBreaker);

    /// <summary>
    /// Transitional factory for call sites that still key on a bare timestamp; the
    /// tie-breaker is the zero payload id, which sorts before all real ids.
    /// </summary>
    public static MessagePageCursor FromTimestampMs(ulong timestampMs) =>
        new(timestampMs, PayloadId.FromGuid(Guid.Empty));
}
