using Percolator.Domain.Channels.ValueObjects;

namespace Percolator.Apps.Chat.Features.Messaging;

public sealed record ExpirationTimerUpdateDto(
    ChannelId ChannelId,
    uint? TimerSeconds,
    ulong TimestampUnixMs);
