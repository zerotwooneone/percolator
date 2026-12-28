using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Messaging;

public interface IConversationListQueryService
{
    Task<IReadOnlyList<ConversationSummaryReadModel>> GetConversationsAsync(
        PublicIdentityId currentUserId,
        ulong currentTimestampMs,
        CancellationToken ct = default);

    /// <summary>
    /// Single-peer direct-channel lookup. Answers "does a direct channel to
    /// <paramref name="peerId"/> exist" without materializing the entire conversation
    /// list — the same projection as <see cref="GetConversationsAsync"/>, scoped to
    /// one channel's queries.
    /// </summary>
    Task<ConversationSummaryReadModel?> GetDirectChannelByPeerAsync(
        PublicIdentityId currentUserId,
        PublicIdentityId peerId,
        ulong currentTimestampMs,
        CancellationToken ct = default);
}
