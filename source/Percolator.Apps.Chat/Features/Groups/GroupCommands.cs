using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Groups;

/// <summary>
/// Caller-supplied avatar image for group creation / avatar mutation. The stream is
/// sanitized (metadata stripped, format sniffed, size-bounded) by the service before
/// upload; the caller retains ownership and must dispose it.
/// </summary>
public sealed record GroupAvatarUpload(
    Stream ImageStream,
    string MimeType,
    int? Width = null,
    int? Height = null);

public sealed record CreateGroupCommand(
    PublicIdentityId CreatorId,
    string Title,
    RelayEndpoint Relay,
    IReadOnlyList<PublicIdentityId> Invitees,
    string? Description = null,
    GroupAvatarUpload? Avatar = null);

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

/// <summary>
/// Admin-only group avatar mutation (Signal GV2 group profile). A <c>null</c>
/// <see cref="Avatar"/> clears the custom avatar back to the identicon fallback.
/// </summary>
public sealed record SetGroupAvatarCommand(
    ChannelId ChannelId,
    PublicIdentityId ActorId,
    GroupAvatarUpload? Avatar);

/// <summary>
/// Admin-only group description mutation (Signal GV2 group profile). A <c>null</c>
/// or whitespace <see cref="Description"/> clears the description.
/// </summary>
public sealed record SetGroupDescriptionCommand(
    ChannelId ChannelId,
    PublicIdentityId ActorId,
    string? Description);
