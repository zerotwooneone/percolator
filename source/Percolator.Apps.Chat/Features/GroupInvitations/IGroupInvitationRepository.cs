using Percolator.Domain.Identities;

namespace Percolator.Apps.Chat.Features.GroupInvitations;

public interface IGroupInvitationRepository
{
    Task AddAsync(PendingGroupInvitation invitation, CancellationToken ct = default);
    Task<PendingGroupInvitation?> GetByIdAsync(PublicIdentityId recipientId, InvitationId invitationId, CancellationToken ct = default);
    Task UpdateAsync(PendingGroupInvitation invitation, CancellationToken ct = default);
    Task<IReadOnlyList<PendingGroupInvitation>> GetAllPendingAsync(PublicIdentityId? recipientId = null, CancellationToken ct = default);
    Task<int> PurgeExpiredAsync(ulong currentTimestampUnixMs, CancellationToken ct = default);
}
