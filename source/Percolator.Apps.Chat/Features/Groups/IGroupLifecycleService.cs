using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Groups;

/// <summary>
/// Driving port for group lifecycle orchestration: creation, invitation acceptance/decline,
/// eviction, rename, inbound group-change application, and invitation expiry.
/// Strict CQRS: write/command orchestration only — read queries stay on the query services.
/// </summary>
public interface IGroupLifecycleService
{
    ValueTask<DomainResult<ChannelId>> CreateGroupAsync(CreateGroupCommand command, CancellationToken ct = default);

    ValueTask<DomainResult> AcceptGroupInvitationAsync(AcceptGroupInvitationCommand command, CancellationToken ct = default);

    ValueTask<DomainResult> DeclineGroupInvitationAsync(DeclineGroupInvitationCommand command, CancellationToken ct = default);

    ValueTask<DomainResult> EvictGroupMemberAsync(EvictGroupMemberCommand command, CancellationToken ct = default);

    ValueTask<DomainResult> RenameGroupAsync(RenameGroupCommand command, CancellationToken ct = default);
    ValueTask<DomainResult> SetGroupDisappearingTimerAsync(
        ChannelId channelId,
        PublicIdentityId actorId,
        uint? timerSeconds,
        CancellationToken ct = default);

    ValueTask<DomainResult> ApplyInboundGroupChangeAsync(ApplyInboundGroupChangeCommand command, CancellationToken ct = default);

    ValueTask<DomainResult> ChangeMemberRoleAsync(ChangeGroupMemberRoleCommand command, CancellationToken ct = default);

    ValueTask<DomainResult<Percolator.Apps.Chat.Features.GroupInvitations.InvitationId>> InviteGroupMemberAsync(InviteGroupMemberCommand command, CancellationToken ct = default);

    ValueTask<DomainResult> UpdateOwnMemberProfileAsync(UpdateOwnGroupProfileCommand command, CancellationToken ct = default);

    /// <summary>
    /// Admin-only avatar mutation: sanitizes and uploads the image as an encrypted blob,
    /// commits the new avatar reference to the relay ledger, then fans the signed change
    /// out to members. <c>Avatar = null</c> clears the custom avatar.
    /// </summary>
    ValueTask<DomainResult> SetGroupAvatarAsync(SetGroupAvatarCommand command, CancellationToken ct = default);

    /// <summary>
    /// Admin-only description mutation: validates the ≤480-char description, commits the
    /// encrypted field to the relay ledger, then fans the signed change out to members.
    /// <c>Description = null</c>/whitespace clears it.
    /// </summary>
    ValueTask<DomainResult> SetGroupDescriptionAsync(SetGroupDescriptionCommand command, CancellationToken ct = default);

    /// <summary>
    /// Pure application-layer sweep transitioning <c>Invited</c> members past the invitation TTL
    /// to <c>Expired</c> and expiring stale inbound pending invitations. Invoked by a thin worker
    /// in Infrastructure — no hosting dependency lives here.
    /// </summary>
    ValueTask<DomainResult> ExpireStaleInvitationsAsync(CancellationToken ct = default);
}
