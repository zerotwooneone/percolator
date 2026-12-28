using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.GroupInvitations;

/// <summary>
/// Handles pairwise transport of group invitation messages and inbound invitation persistence.
/// Accept/decline orchestration lives in <c>IGroupLifecycleService</c> � invitations are
/// self-promoted or self-declined through the anonymous group relay, never through this service.
/// </summary>
public sealed class GroupInvitationService
{
    private static readonly DomainError DuplicateInvitationError = new("DUPLICATE_INVITATION", "Group invitation already exists.");

    private readonly IGroupInvitationRepository _invitationRepo;

    public GroupInvitationService(
        IGroupInvitationRepository invitationRepo)
    {
        _invitationRepo = invitationRepo ?? throw new ArgumentNullException(nameof(invitationRepo));
    }

    public async ValueTask<DomainResult> ReceiveInvitationAsync(PublicIdentityId recipientId, GroupInvitationDto dto, PublicIdentityId inviterId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dto);

        var existing = await _invitationRepo.GetByIdAsync(recipientId, dto.InvitationId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return DomainResult.Failure(DuplicateInvitationError);
        }

        var invitation = new PendingGroupInvitation(
            recipientId,
            dto.InvitationId,
            dto.TargetGroupChannelId,
            dto.GroupName,
            inviterId,
            dto.RelayEndpoint,
            dto.ExpiresAtUnixMs,
            initialMembers: dto.Members,
            groupMasterKey: dto.GroupMasterKey,
            zkGroupPublicParams: dto.ZkGroupPublicParams,
            revision: dto.Revision,
            relaySigningPublicKey: dto.RelaySigningPublicKey);

        await _invitationRepo.AddAsync(invitation, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }
}
