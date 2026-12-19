using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Groups;

public sealed record CreateGroupCommand(
    PublicIdentityId CreatorId,
    string Title,
    RelayEndpoint Relay,
    IReadOnlyList<PublicIdentityId> Invitees);

public sealed record AcceptGroupInvitationCommand(
    InvitationId InvitationId,
    PublicIdentityId AccepterId);

public sealed record DeclineGroupInvitationCommand(
    InvitationId InvitationId,
    PublicIdentityId DeclinerId);

public sealed record EvictGroupMemberCommand(
    ChannelId ChannelId,
    PublicIdentityId ActorId,
    PublicIdentityId TargetMemberId);

public sealed record RenameGroupCommand(
    ChannelId ChannelId,
    PublicIdentityId ActorId,
    string NewTitle);

public sealed record ApplyInboundGroupChangeCommand(
    ChannelId ChannelId,
    PublicIdentityId LocalMemberId,
    SignedGroupChangeBytes SignedGroupChange);

public sealed record ChangeGroupMemberRoleCommand(
    ChannelId ChannelId,
    PublicIdentityId ActorId,
    PublicIdentityId TargetMemberId,
    Percolator.Domain.Channels.ValueObjects.ChannelRole NewRole);

public sealed record InviteGroupMemberCommand(
    ChannelId ChannelId,
    PublicIdentityId ActorId,
    PublicIdentityId InviteeId,
    Percolator.Domain.Channels.ValueObjects.ChannelRole Role = Percolator.Domain.Channels.ValueObjects.ChannelRole.Member);

public sealed record UpdateOwnGroupProfileCommand(
    ChannelId ChannelId,
    PublicIdentityId ActorId);
