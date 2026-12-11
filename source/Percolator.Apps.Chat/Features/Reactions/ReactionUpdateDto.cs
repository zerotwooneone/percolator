using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Reactions;

public sealed record ReactionUpdateDto(
    PayloadId TargetPayloadId,
    ChannelId ChannelId,
    string Emoji,
    ReactionAction Action,
    ulong TimestampUnixMs);
