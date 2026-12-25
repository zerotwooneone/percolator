using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.GroupInvitations;

/// <summary>
/// Wire format for a group invitation. Carries the group master key, public parameters,
/// and the revision at invitation time so the invitee can decrypt group state and
/// self-promote through the relay without contacting the inviter (session-flow �7.2).
/// </summary>
public sealed record GroupInvitationDto(
    InvitationId InvitationId,
    ChannelId TargetGroupChannelId,
    string GroupName,
    string? RelayEndpoint,
    ulong ExpiresAtUnixMs,
    IdentityKey RelaySigningPublicKey,
    IReadOnlyList<PublicIdentityId>? Members = null,
    byte[]? GroupMasterKey = null,
    byte[]? ZkGroupPublicParams = null,
    uint Revision = 0);
