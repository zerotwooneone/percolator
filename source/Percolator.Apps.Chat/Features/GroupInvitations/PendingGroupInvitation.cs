using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.GroupInvitations;

public sealed class PendingGroupInvitation
{
    public static readonly DomainError InvitationExpiredError = new("INVITATION_EXPIRED", "The group invitation has expired.");
    public static readonly DomainError InvalidStateTransitionError = new("INVALID_STATE_TRANSITION", "Cannot transition invitation from its current state.");

    /// <summary>The local persona that received this invitation (multi-persona vault scoping).</summary>
    public PublicIdentityId RecipientIdentityId { get; }
    public InvitationId InvitationId { get; }
    public ChannelId TargetGroupChannelId { get; }
    public string GroupName { get; }
    public PublicIdentityId InviterId { get; }
    public string? RelayEndpoint { get; }
    public ulong ExpiresAtUnixMs { get; }
    public IReadOnlyList<PublicIdentityId>? InitialMembers { get; }

    /// <summary>
    /// The 32-byte group master key, required for the invitee to derive credentials,
    /// decrypt relay group state, and self-promote without contacting the inviter.
    /// </summary>
    public byte[]? GroupMasterKey { get; }

    /// <summary>
    /// The serialized ZK group public parameters for the group.
    /// </summary>
    public byte[]? ZkGroupPublicParams { get; }

    /// <summary>
    /// The group ledger revision at the time the invitation was issued.
    /// </summary>
    public uint Revision { get; }

    /// <summary>
    /// The 32-byte Ed25519 signing public key of the group relay, pinned at invitation
    /// time (TOFU). Verified against <c>IRelayDirectory</c> when the invitation is accepted.
    /// </summary>
    public IdentityKey RelaySigningPublicKey { get; }

    public GroupInvitationStatus Status { get; private set; }
    public ulong? RespondedAtUnixMs { get; private set; }

    public PendingGroupInvitation(
        PublicIdentityId recipientIdentityId,
        InvitationId invitationId,
        ChannelId targetGroupChannelId,
        string groupName,
        PublicIdentityId inviterId,
        string? relayEndpoint,
        ulong expiresAtUnixMs,
        IdentityKey relaySigningPublicKey,
        GroupInvitationStatus status = GroupInvitationStatus.Pending,
        ulong? respondedAtUnixMs = null,
        IReadOnlyList<PublicIdentityId>? initialMembers = null,
        byte[]? groupMasterKey = null,
        byte[]? zkGroupPublicParams = null,
        uint revision = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupName);

        RecipientIdentityId = recipientIdentityId;
        InvitationId = invitationId;
        TargetGroupChannelId = targetGroupChannelId;
        GroupName = groupName;
        InviterId = inviterId;
        RelayEndpoint = relayEndpoint;
        ExpiresAtUnixMs = expiresAtUnixMs;
        Status = status;
        RespondedAtUnixMs = respondedAtUnixMs;
        InitialMembers = initialMembers;
        GroupMasterKey = groupMasterKey;
        ZkGroupPublicParams = zkGroupPublicParams;
        Revision = revision;
        RelaySigningPublicKey = relaySigningPublicKey;
    }

    public DomainResult Accept(ulong timestampUnixMs)
    {
        if (Status != GroupInvitationStatus.Pending)
        {
            return DomainResult.Failure(InvalidStateTransitionError);
        }

        if (timestampUnixMs >= ExpiresAtUnixMs)
        {
            Status = GroupInvitationStatus.Expired;
            return DomainResult.Failure(InvitationExpiredError);
        }

        Status = GroupInvitationStatus.Accepted;
        RespondedAtUnixMs = timestampUnixMs;
        return DomainResult.Success();
    }

    public DomainResult Decline(ulong timestampUnixMs)
    {
        if (Status != GroupInvitationStatus.Pending)
        {
            return DomainResult.Failure(InvalidStateTransitionError);
        }

        if (timestampUnixMs >= ExpiresAtUnixMs)
        {
            Status = GroupInvitationStatus.Expired;
            return DomainResult.Failure(InvitationExpiredError);
        }

        Status = GroupInvitationStatus.Declined;
        RespondedAtUnixMs = timestampUnixMs;
        return DomainResult.Success();
    }

    public bool CheckExpiration(ulong currentTimestampUnixMs)
    {
        if (Status == GroupInvitationStatus.Pending && currentTimestampUnixMs >= ExpiresAtUnixMs)
        {
            Status = GroupInvitationStatus.Expired;
            return true;
        }

        return false;
    }
}
