using Percolator.Domain.Identities;

namespace Percolator.Apps.Chat.Features.GroupInvitations;

public interface IGroupInvitationQueryService
{
    Task<IReadOnlyList<GroupInvitationSummaryReadModel>> GetPendingInvitationsAsync(PublicIdentityId recipientId, CancellationToken ct = default);
}
