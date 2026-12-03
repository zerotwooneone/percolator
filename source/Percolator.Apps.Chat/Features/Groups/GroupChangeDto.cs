using Percolator.Domain.Channels.ValueObjects;

namespace Percolator.Apps.Chat.Features.Groups;

/// <summary>
/// Wire format for a relay-signed group change notification fanned out to active members.
/// Carries the opaque signed change bytes exactly as committed by the relay.
/// </summary>
public sealed record GroupChangeDto(
    ChannelId ChannelId,
    byte[] SignedGroupChange);
