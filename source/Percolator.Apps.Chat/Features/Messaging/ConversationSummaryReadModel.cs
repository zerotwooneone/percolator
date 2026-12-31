using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Messaging;

public enum ConversationChannelKind
{
    Direct = 0,
    Group = 1
}

public sealed record ConversationSummaryReadModel(
    ChannelId ChannelId,
    ConversationChannelKind Kind,
    PublicIdentityId? RemotePeerId,
    string Title,
    string LastMessageSnippet,
    ulong LastActivityTimestampUnixMs,
    int UnreadCount,
    PublicIdentityId? LastAuthorId,
    bool IsPendingAcceptance,
    string? RelayEndpoint,
    PublicIdentityId? RelayIdentityId,
    /// <summary>Group-only: SHA256 (hex, truncated) of the serialized avatar reference —
    /// a mutation-sensitive hint the desktop avatar cache uses as a fast-path key.
    /// Null for direct conversations and avatar-less groups.</summary>
    string? AvatarHash = null);
