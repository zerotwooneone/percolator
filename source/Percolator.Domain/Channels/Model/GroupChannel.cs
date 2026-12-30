using System.ComponentModel;
using Percolator.Domain.Channels.Events;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Channels.Model;

/// <summary>
/// Group channel aggregate aligned with Signal's Private Group System (Groups V2).
/// Members pass through an explicit <see cref="MembershipState"/> lifecycle:
/// admins invite (<c>Invited</c>), invitees self-promote (<c>Active</c>) or self-decline (<c>Declined</c>),
/// and stale invitations are expired locally. Every post-genesis structural mutation increments
/// <see cref="CurrentEpoch"/> 1:1 with the relay ledger revision.
/// </summary>
public sealed class GroupChannel : AggregateRoot<ChannelId>
{
    public const int MaxRetainedPayloads = 1000;
    public const int MaxGroupMembers = 1000;

    public override ChannelId Id { get; }
    public string Name { get; private set; }
    public EpochNumber CurrentEpoch { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset LastActivityUtc { get; private set; }
    public RelayEndpoint? RelayEndpoint { get; private set; }

    /// <summary>
    /// Canonical relay identity (derived from the relay's pinned signing key) hosting this group.
    /// <see cref="RelayEndpoint"/> remains a network dial hint only.
    /// </summary>
    public PublicIdentityId? RelayIdentityId { get; private set; }

    /// <summary>
    /// Channel-level disappearing message timer in seconds; <c>null</c> means disabled.
    /// Countdown starts at message receipt and is never retroactively applied to older messages.
    /// </summary>
    public uint? DisappearingMessageTimerSeconds { get; private set; }

    /// <summary>
    /// Group profile avatar state (Signal GV2 parity); <see cref="GroupAvatarState.None"/>
    /// means clients render a deterministic identicon fallback.
    /// </summary>
    public GroupAvatarState Avatar { get; private set; } = new GroupAvatarState.None();

    /// <summary>
    /// Optional group description (Signal GV2 parity); <c>null</c> means unset.
    /// </summary>
    public GroupDescription? Description { get; private set; }

    private readonly List<ChannelMember> _members = [];
    private readonly Dictionary<PublicIdentityId, ChannelMember> _membersById = [];
    public IReadOnlyCollection<ChannelMember> Members => _members.AsReadOnly();

    public IEnumerable<ChannelMember> ActiveMembers => _members.Where(m => m.IsActive);
    public IEnumerable<ChannelMember> PendingMembers => _members.Where(m => m.IsInvited);

    private readonly List<ChannelPayload> _payloads = [];
    private readonly HashSet<PayloadId> _payloadIds = [];
    public IReadOnlyList<ChannelPayload> Payloads => _payloads.AsReadOnly();

    private GroupChannel(
        ChannelId id,
        string name,
        EpochNumber initialEpoch,
        DateTimeOffset createdAtUtc,
        RelayEndpoint? relayEndpoint = null,
        PublicIdentityId? relayIdentityId = null,
        GroupAvatarState? avatar = null,
        GroupDescription? description = null)
    {
        Id = id;
        Name = name;
        CurrentEpoch = initialEpoch;
        CreatedAtUtc = createdAtUtc;
        LastActivityUtc = createdAtUtc;
        RelayEndpoint = relayEndpoint;
        RelayIdentityId = relayIdentityId;
        Avatar = avatar ?? new GroupAvatarState.None();
        Description = description;
    }

    /// <summary>
    /// Creates the genesis group at <see cref="EpochNumber.Genesis"/> (relay revision 0).
    /// The creator is an <c>Active</c> admin; any initial invitees are added directly as
    /// <c>Invited</c> <b>without</b> incrementing the epoch, since they are part of the
    /// genesis roster state.
    /// </summary>
    public static DomainResult<GroupChannel> CreateGenesis(
        ChannelId id,
        PublicIdentityId creatorId,
        string name,
        IDateTimeProvider timeProvider,
        RelayEndpoint? relayEndpoint = null,
        IEnumerable<PublicIdentityId>? initialInvitees = null,
        PublicIdentityId? relayIdentityId = null,
        GroupAvatarState? avatar = null,
        GroupDescription? description = null)
        => CreateGenesisInternal(id, creatorId, name, timeProvider, relayEndpoint, initialInvitees, creatorProfileCredential: null, relayIdentityId, avatar, description);

    public static DomainResult<GroupChannel> CreateGenesis(
        ChannelId id,
        PublicIdentityId creatorId,
        string name,
        GroupMemberProfileCredential creatorProfileCredential,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        RelayEndpoint? relayEndpoint = null,
        IEnumerable<PublicIdentityId>? initialInvitees = null,
        PublicIdentityId? relayIdentityId = null,
        GroupAvatarState? avatar = null,
        GroupDescription? description = null)
    {
        ArgumentNullException.ThrowIfNull(creatorProfileCredential);
        ArgumentNullException.ThrowIfNull(cryptoEngine);

        if (!creatorProfileCredential.VerifySignature(id, creatorId, cryptoEngine))
        {
            return DomainResult<GroupChannel>.Failure(
                new DomainError("INVALID_CREDENTIAL_SIGNATURE", "Member profile credential signature verification failed."));
        }

        return CreateGenesisInternal(id, creatorId, name, timeProvider, relayEndpoint, initialInvitees, creatorProfileCredential, relayIdentityId, avatar, description);
    }

    private static DomainResult<GroupChannel> CreateGenesisInternal(
        ChannelId id,
        PublicIdentityId creatorId,
        string name,
        IDateTimeProvider timeProvider,
        RelayEndpoint? relayEndpoint,
        IEnumerable<PublicIdentityId>? initialInvitees,
        GroupMemberProfileCredential? creatorProfileCredential,
        PublicIdentityId? relayIdentityId = null,
        GroupAvatarState? avatar = null,
        GroupDescription? description = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return DomainResult<GroupChannel>.Failure(new DomainError("INVALID_NAME", "Channel name cannot be empty."));
        }

        var group = new GroupChannel(id, name, EpochNumber.Genesis, timeProvider.UtcNow, relayEndpoint, relayIdentityId, avatar, description);
        var creatorMember = new ChannelMember(
            creatorId,
            ChannelRole.Admin,
            new MembershipState.Active(EpochNumber.Genesis, timeProvider.UtcNow),
            creatorProfileCredential);
        group._members.Add(creatorMember);
        group._membersById[creatorId] = creatorMember;

        if (initialInvitees != null)
        {
            foreach (var inviteeId in initialInvitees)
            {
                if (inviteeId == creatorId || group._membersById.ContainsKey(inviteeId))
                {
                    continue;
                }

                var invitee = new ChannelMember(
                    inviteeId,
                    ChannelRole.Member,
                    new MembershipState.Invited(creatorId, timeProvider.UtcNow));
                group._membersById[inviteeId] = invitee;
                group._members.Add(invitee);
            }
        }

        return DomainResult<GroupChannel>.Success(group);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static GroupChannel Rehydrate(
        ChannelId id,
        string name,
        EpochNumber epoch,
        DateTimeOffset createdAtUtc,
        DateTimeOffset lastActivityUtc,
        IEnumerable<ChannelMember> members,
        IEnumerable<ChannelPayload>? payloads = null,
        RelayEndpoint? relayEndpoint = null,
        uint? disappearingMessageTimerSeconds = null,
        PublicIdentityId? relayIdentityId = null,
        GroupAvatarState? avatar = null,
        GroupDescription? description = null)
    {
        if (!id.IsValid) throw new ArgumentException("ChannelId cannot be empty.", nameof(id));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Group name cannot be null or whitespace.", nameof(name));
        ArgumentNullException.ThrowIfNull(members);

        if (!DisappearingMessageTimerRules.TryNormalize(disappearingMessageTimerSeconds, out var normalizedTimer)) throw new ArgumentOutOfRangeException(nameof(disappearingMessageTimerSeconds), disappearingMessageTimerSeconds, "Invalid disappearing message timer.");

        var channel = new GroupChannel(id, name, epoch, createdAtUtc, relayEndpoint, relayIdentityId, avatar, description)
        {
            LastActivityUtc = lastActivityUtc,
            DisappearingMessageTimerSeconds = normalizedTimer
        };

        bool hasActiveAdmin = false;
        foreach (var member in members)
        {
            ArgumentNullException.ThrowIfNull(member);
            if (!channel._membersById.TryAdd(member.Id, member))
            {
                throw new ArgumentException($"Duplicate member with identity {member.Id} cannot be rehydrated.", nameof(members));
            }
            channel._members.Add(member);
            if (member.Role == ChannelRole.Admin && member.IsActive)
            {
                hasActiveAdmin = true;
            }
        }

        if (channel._members.Count == 0)
        {
            throw new ArgumentException("GroupChannel must contain at least one member upon rehydration.", nameof(members));
        }

        if (channel._members.Count > MaxGroupMembers)
        {
            throw new ArgumentException($"GroupChannel cannot have more than {MaxGroupMembers} members.", nameof(members));
        }

        if (!hasActiveAdmin)
        {
            throw new ArgumentException("GroupChannel must contain at least one active admin upon rehydration.", nameof(members));
        }

        if (payloads != null)
        {
            foreach (var payload in payloads)
            {
                ArgumentNullException.ThrowIfNull(payload);
                if (!channel._payloadIds.Add(payload.Id))
                {
                    throw new ArgumentException($"Duplicate payload with ID {payload.Id} cannot be rehydrated.", nameof(payloads));
                }
                channel._payloads.Add(payload);
            }

            if (channel._payloads.Count > MaxRetainedPayloads)
            {
                throw new ArgumentException($"GroupChannel cannot retain more than {MaxRetainedPayloads} payloads.", nameof(payloads));
            }
        }
        return channel;
    }

    /// <summary>
    /// Admin-authorized invitation. Rejects invitees that are already <c>Active</c> or <c>Invited</c>,
    /// but allows re-inviting <c>Declined</c>/<c>Expired</c> members.
    /// </summary>
    public DomainResult InviteMember(
        PublicIdentityId actorId,
        PublicIdentityId inviteeId,
        ChannelRole role,
        IDateTimeProvider timeProvider)
    {
        if (!IsActiveAdmin(actorId))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active channel admins can invite new members."));
        }

        if (_membersById.TryGetValue(inviteeId, out var existing))
        {
            if (existing.IsActive || existing.IsInvited)
            {
                return DomainResult.Failure(new DomainError("MEMBER_ALREADY_EXISTS", "Member is already active or invited in this channel."));
            }

            var reInvite = existing.MarkInvited(actorId, timeProvider.UtcNow);
            if (reInvite.IsFailure)
            {
                return reInvite;
            }

            existing.ChangeRole(role);
        }
        else
        {
            if (_members.Count >= MaxGroupMembers)
            {
                return DomainResult.Failure(new DomainError("MAX_GROUP_CAPACITY_EXCEEDED", $"Group size cannot exceed {MaxGroupMembers} members."));
            }

            var invitee = new ChannelMember(inviteeId, role, new MembershipState.Invited(actorId, timeProvider.UtcNow));
            _members.Add(invitee);
            _membersById[inviteeId] = invitee;
        }

        CurrentEpoch = CurrentEpoch.Next();
        LastActivityUtc = timeProvider.UtcNow;

        AddDomainEvent(new MemberInvitedEvent(Id, inviteeId, actorId, role, CurrentEpoch, LastActivityUtc));

        return DomainResult.Success();
    }

    /// <summary>
    /// Invitee self-promotion from <c>Invited</c> to <c>Active</c>; no admin authorization required.
    /// </summary>
    public DomainResult PromotePendingMember(
        PublicIdentityId memberId,
        IDateTimeProvider timeProvider)
        => PromotePendingMemberInternal(memberId, timeProvider, profileCredential: null);

    public DomainResult PromotePendingMember(
        PublicIdentityId memberId,
        GroupMemberProfileCredential profileCredential,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(profileCredential);
        ArgumentNullException.ThrowIfNull(cryptoEngine);

        if (!profileCredential.VerifySignature(Id, memberId, cryptoEngine))
        {
            return DomainResult.Failure(
                new DomainError("INVALID_CREDENTIAL_SIGNATURE", "Member profile credential signature verification failed."));
        }

        return PromotePendingMemberInternal(memberId, timeProvider, profileCredential);
    }

    private DomainResult PromotePendingMemberInternal(
        PublicIdentityId memberId,
        IDateTimeProvider timeProvider,
        GroupMemberProfileCredential? profileCredential)
    {
        if (!_membersById.TryGetValue(memberId, out var member))
        {
            return DomainResult.Failure(new DomainError("MEMBER_NOT_FOUND", "Member does not exist in channel."));
        }

        var newEpoch = CurrentEpoch.Next();
        var transition = member.Activate(newEpoch, timeProvider.UtcNow);
        if (transition.IsFailure)
        {
            return transition;
        }

        if (profileCredential is not null)
        {
            var setCred = member.SetProfileCredential(profileCredential);
            if (setCred.IsFailure)
            {
                return setCred;
            }
        }

        CurrentEpoch = newEpoch;
        LastActivityUtc = timeProvider.UtcNow;

        AddDomainEvent(new MemberJoinedEvent(Id, memberId, member.Role, CurrentEpoch, LastActivityUtc));

        return DomainResult.Success();
    }

    /// <summary>
    /// Invitee self-decline; no admin authorization required.
    /// </summary>
    public DomainResult DeclineInvitation(
        PublicIdentityId memberId,
        IDateTimeProvider timeProvider)
    {
        if (!_membersById.TryGetValue(memberId, out var member))
        {
            return DomainResult.Failure(new DomainError("MEMBER_NOT_FOUND", "Member does not exist in channel."));
        }

        var transition = member.MarkDeclined(timeProvider.UtcNow);
        if (transition.IsFailure)
        {
            return transition;
        }

        CurrentEpoch = CurrentEpoch.Next();
        LastActivityUtc = timeProvider.UtcNow;

        AddDomainEvent(new MemberInvitationDeclinedEvent(Id, memberId, CurrentEpoch, LastActivityUtc));

        return DomainResult.Success();
    }

    /// <summary>
    /// Local sweep of a stale invitation. Does not increment the epoch; the relay roster is unaffected.
    /// </summary>
    public DomainResult ExpireInvitation(
        PublicIdentityId memberId,
        IDateTimeProvider timeProvider)
    {
        if (!_membersById.TryGetValue(memberId, out var member))
        {
            return DomainResult.Failure(new DomainError("MEMBER_NOT_FOUND", "Member does not exist in channel."));
        }

        return member.MarkExpired(timeProvider.UtcNow);
    }

    /// <summary>
    /// Removes a member. Requires the actor is an <c>Active</c> admin, or a self-leave where
    /// <c>actorId == targetId</c> and the member is <c>Active</c>. The last active admin can never be removed.
    /// </summary>
    public DomainResult RemoveMember(
        PublicIdentityId actorId,
        PublicIdentityId targetMemberId,
        IDateTimeProvider timeProvider)
    {
        if (!_membersById.TryGetValue(targetMemberId, out var memberToRemove))
        {
            return DomainResult.Failure(new DomainError("MEMBER_NOT_FOUND", "Member does not exist in channel."));
        }

        var isSelfLeave = actorId == targetMemberId;
        if (isSelfLeave)
        {
            if (!memberToRemove.IsActive)
            {
                return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active members can leave the channel; invited members must decline their invitation instead."));
            }
        }
        else if (!IsActiveAdmin(actorId))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active channel admins can remove members."));
        }

        if (memberToRemove.Role == ChannelRole.Admin && memberToRemove.IsActive && CountActiveAdmins() <= 1)
        {
            return DomainResult.Failure(new DomainError("CANNOT_REMOVE_LAST_ADMIN", "Cannot remove the last remaining active admin from the channel."));
        }

        RemoveMemberCore(memberToRemove, timeProvider);

        return DomainResult.Success();
    }

    /// <summary>
    /// Removes a member on the authority of the relay roster (e.g. the local persona
    /// converging after the relay rejects its membership presentation). No actor
    /// authorization or last-admin guard applies: the remote roster is authoritative
    /// and the group is already headless for the removed member.
    /// </summary>
    public DomainResult RemoveMemberByRosterAuthority(
        PublicIdentityId targetMemberId,
        IDateTimeProvider timeProvider)
    {
        if (!_membersById.TryGetValue(targetMemberId, out var memberToRemove))
        {
            return DomainResult.Failure(new DomainError("MEMBER_NOT_FOUND", "Member does not exist in channel."));
        }

        RemoveMemberCore(memberToRemove, timeProvider);

        return DomainResult.Success();
    }

    private void RemoveMemberCore(ChannelMember memberToRemove, IDateTimeProvider timeProvider)
    {
        memberToRemove.ProfileCredential?.Zeroize();
        _members.Remove(memberToRemove);
        _membersById.Remove(memberToRemove.Id);

        CurrentEpoch = CurrentEpoch.Next();
        LastActivityUtc = timeProvider.UtcNow;

        AddDomainEvent(new MemberRemovedEvent(Id, memberToRemove.Id, CurrentEpoch, LastActivityUtc));
    }

    public DomainResult ChangeMemberRole(
        PublicIdentityId actorId,
        PublicIdentityId targetMemberId,
        ChannelRole newRole,
        IDateTimeProvider timeProvider)
    {
        if (!IsActiveAdmin(actorId))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active channel admins can change member roles."));
        }

        if (!_membersById.TryGetValue(targetMemberId, out var targetMember))
        {
            return DomainResult.Failure(new DomainError("MEMBER_NOT_FOUND", "Target member does not exist in channel."));
        }

        if (!targetMember.IsActive)
        {
            return DomainResult.Failure(new DomainError("MEMBER_NOT_ACTIVE", "Only active members can have their role changed."));
        }

        if (targetMember.Role == newRole)
        {
            return DomainResult.Success();
        }

        if (targetMember.Role == ChannelRole.Admin && newRole != ChannelRole.Admin && CountActiveAdmins() <= 1)
        {
            return DomainResult.Failure(new DomainError("LAST_ADMIN_CANNOT_BE_DEMOTED", "Cannot demote the last remaining active admin in the channel."));
        }

        var transition = targetMember.ChangeRole(newRole);
        if (transition.IsFailure)
        {
            return transition;
        }

        CurrentEpoch = CurrentEpoch.Next();
        LastActivityUtc = timeProvider.UtcNow;

        AddDomainEvent(new ChannelMemberRoleChangedEvent(Id, targetMemberId, newRole, CurrentEpoch, LastActivityUtc));

        return DomainResult.Success();
    }

    public DomainResult RenameGroup(
        PublicIdentityId actorId,
        string newTitle,
        IDateTimeProvider timeProvider)
    {
        if (string.IsNullOrWhiteSpace(newTitle))
        {
            return DomainResult.Failure(new DomainError("INVALID_NAME", "Channel name cannot be empty."));
        }

        if (!IsActiveAdmin(actorId))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active channel admins can rename the channel."));
        }

        if (Name == newTitle)
        {
            return DomainResult.Success();
        }

        Name = newTitle;
        CurrentEpoch = CurrentEpoch.Next();
        LastActivityUtc = timeProvider.UtcNow;

        AddDomainEvent(new GroupRenamedEvent(Id, actorId, newTitle, CurrentEpoch, LastActivityUtc));

        return DomainResult.Success();
    }

    /// <summary>
    /// Admin-authorized disappearing message timer mutation, mirroring the relay ledger's
    /// <c>ModifyTimer</c> mutation. Increments the epoch 1:1 with the relay ledger revision.
    /// </summary>
    public DomainResult SetDisappearingMessageTimer(
        PublicIdentityId actorId,
        uint? seconds,
        IDateTimeProvider timeProvider)
    {
        if (!IsActiveAdmin(actorId))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active channel admins can change the disappearing message timer."));
        }

        if (!DisappearingMessageTimerRules.TryNormalize(seconds, out var normalized))
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_DISAPPEARING_TIMER",
                $"Disappearing message timer must be null, 0, or in range 1..{DisappearingMessageTimerRules.MaxTimerSeconds} seconds."));
        }

        if (DisappearingMessageTimerSeconds == normalized)
        {
            return DomainResult.Success();
        }

        DisappearingMessageTimerSeconds = normalized;
        CurrentEpoch = CurrentEpoch.Next();
        LastActivityUtc = timeProvider.UtcNow;

        return DomainResult.Success();
    }

    /// <summary>
    /// Admin-authorized avatar mutation mirroring the relay ledger's <c>ModifyAvatar</c>
    /// mutation. Passing <see cref="GroupAvatarState.None"/> clears a custom avatar back
    /// to the identicon fallback. Increments the epoch 1:1 with the relay ledger revision.
    /// </summary>
    public DomainResult SetAvatar(
        PublicIdentityId actorId,
        GroupAvatarState avatar,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(avatar);

        if (!IsActiveAdmin(actorId))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active channel admins can change the group avatar."));
        }

        if (Avatar.Equals(avatar))
        {
            return DomainResult.Success();
        }

        Avatar = avatar;
        CurrentEpoch = CurrentEpoch.Next();
        LastActivityUtc = timeProvider.UtcNow;

        AddDomainEvent(new GroupAvatarChangedEvent(Id, actorId, avatar, CurrentEpoch, LastActivityUtc));

        return DomainResult.Success();
    }

    /// <summary>
    /// Admin-authorized description mutation mirroring the relay ledger's
    /// <c>ModifyDescription</c> mutation. Passing <c>null</c> clears the description.
    /// Increments the epoch 1:1 with the relay ledger revision.
    /// </summary>
    public DomainResult SetDescription(
        PublicIdentityId actorId,
        GroupDescription? description,
        IDateTimeProvider timeProvider)
    {
        if (!IsActiveAdmin(actorId))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active channel admins can change the group description."));
        }

        if (Equals(Description, description))
        {
            return DomainResult.Success();
        }

        Description = description;
        CurrentEpoch = CurrentEpoch.Next();
        LastActivityUtc = timeProvider.UtcNow;

        AddDomainEvent(new GroupDescriptionChangedEvent(Id, actorId, description, CurrentEpoch, LastActivityUtc));

        return DomainResult.Success();
    }

    public DomainResult UpdateMemberProfileCredential(
        PublicIdentityId actorId,
        GroupMemberProfileCredential credential,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(cryptoEngine);

        if (!_membersById.TryGetValue(actorId, out var member) || !member.IsActive)
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active channel members can update their profile credential."));
        }

        if (!credential.VerifySignature(Id, actorId, cryptoEngine))
        {
            return DomainResult.Failure(new DomainError("INVALID_CREDENTIAL_SIGNATURE", "Member profile credential signature verification failed."));
        }

        if (member.ProfileCredential is { } existing && credential.ProfileRevision < existing.ProfileRevision)
        {
            return DomainResult.Failure(new DomainError("STALE_PROFILE_REVISION", "Cannot downgrade member profile credential revision."));
        }

        var setCred = member.SetProfileCredential(credential);
        if (setCred.IsFailure)
        {
            return setCred;
        }
        CurrentEpoch = CurrentEpoch.Next();
        LastActivityUtc = timeProvider.UtcNow;
        AddDomainEvent(new MemberProfileUpdatedEvent(Id, actorId, credential.ProfileRevision, CurrentEpoch, LastActivityUtc));
        return DomainResult.Success();
    }

    public DomainResult AppendPayload(ChannelPayload payload, IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (!payload.Id.IsValid)
        {
            return DomainResult.Failure(new DomainError("INVALID_PAYLOAD_ID", "Payload identifier cannot be empty."));
        }

        if (payload.ChannelId != Id)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Payload does not belong to this group channel."));
        }

        if (!_membersById.TryGetValue(payload.AuthorId, out var author) || !author.IsActive)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.SenderNotMember, "Payload author is not an active member of this channel."));
        }

        if (!_payloadIds.Add(payload.Id))
        {
            return DomainResult.Failure(new DomainError("DUPLICATE_PAYLOAD_ID", "A payload with this identifier has already been appended to the channel."));
        }

        while (_payloads.Count >= MaxRetainedPayloads)
        {
            var oldest = _payloads[0];
            _payloads.RemoveAt(0);
            _payloadIds.Remove(oldest.Id);
        }

        _payloads.Add(payload);
        LastActivityUtc = timeProvider.UtcNow;

        AddDomainEvent(new PayloadAppendedEvent(Id, payload.Id, LastActivityUtc));

        return DomainResult.Success();
    }

    public DomainResult Rebase(
        EpochNumber newEpoch,
        IEnumerable<ChannelMember> currentMembers,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        string? title = null,
        bool updateDisappearingTimer = false,
        uint? disappearingMessageTimerSeconds = null,
        bool updateGroupProfile = false,
        GroupAvatarState? avatar = null,
        GroupDescription? description = null)
    {
        if (newEpoch.Value < CurrentEpoch.Value)
        {
            return DomainResult.Failure(new DomainError(
                "EPOCH_ROLLBACK_NOT_ALLOWED",
                $"Cannot rebase channel from epoch {CurrentEpoch.Value} back to {newEpoch.Value}."));
        }

        if (currentMembers == null)
        {
            return DomainResult.Failure(new DomainError(
                "EMPTY_ROSTER",
                "Rebased channel roster cannot be null or empty."));
        }

        var rosterList = currentMembers as IReadOnlyList<ChannelMember> ?? currentMembers.ToList();
        if (rosterList.Count == 0)
        {
            return DomainResult.Failure(new DomainError(
                "EMPTY_ROSTER",
                "Rebased channel roster must contain at least one member."));
        }

        bool hasActiveAdmin = false;
        foreach (var m in rosterList)
        {
            if (m.Role == ChannelRole.Admin && m.IsActive)
            {
                hasActiveAdmin = true;
                break;
            }
        }

        if (!hasActiveAdmin)
        {
            return DomainResult.Failure(new DomainError(
                "NO_ADMIN_IN_ROSTER",
                "Rebased channel roster must contain at least one active administrator."));
        }

        if (rosterList.Count > MaxGroupMembers)
        {
            return DomainResult.Failure(new DomainError(
                "MAX_GROUP_CAPACITY_EXCEEDED",
                $"Rebased channel roster cannot exceed {MaxGroupMembers} members."));
        }

        ArgumentNullException.ThrowIfNull(cryptoEngine);
        var seenIds = new HashSet<PublicIdentityId>(rosterList.Count);
        foreach (var member in rosterList)
        {
            if (!seenIds.Add(member.Id))
            {
                return DomainResult.Failure(new DomainError(
                    "DUPLICATE_MEMBER",
                    $"Duplicate member {member.Id} in rebased roster."));
            }

            if (member.ProfileCredential is not null && !member.ProfileCredential.VerifySignature(Id, member.Id, cryptoEngine))
            {
                return DomainResult.Failure(new DomainError(
                    "INVALID_CREDENTIAL_SIGNATURE",
                    "Member profile credential signature verification failed."));
            }
        }

        uint? normalizedTimer = DisappearingMessageTimerSeconds;
        if (updateDisappearingTimer &&
            !DisappearingMessageTimerRules.TryNormalize(disappearingMessageTimerSeconds, out normalizedTimer))
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_DISAPPEARING_TIMER",
                $"Disappearing message timer must be null, 0, or in range 1..{DisappearingMessageTimerRules.MaxTimerSeconds} seconds."));
        }

        var incomingCredByMember = rosterList
            .Where(m => m.ProfileCredential is not null)
            .ToDictionary(m => m.Id, m => m.ProfileCredential!);

        foreach (var existingMember in _members)
        {
            if (existingMember.ProfileCredential is { } oldCred &&
                (!incomingCredByMember.TryGetValue(existingMember.Id, out var newCred) || !ReferenceEquals(oldCred, newCred)))
            {
                oldCred.Dispose();
            }
        }

        _members.Clear();
        _membersById.Clear();
        foreach (var member in rosterList)
        {
            _membersById.Add(member.Id, member);
            _members.Add(member);
        }

        CurrentEpoch = newEpoch;
        if (title is not null)
        {
            Name = title;
        }

        if (updateDisappearingTimer)
        {
            DisappearingMessageTimerSeconds = normalizedTimer;
        }

        if (updateGroupProfile)
        {
            Avatar = avatar ?? new GroupAvatarState.None();
            Description = description;
        }

        LastActivityUtc = timeProvider.UtcNow;
        return DomainResult.Success();
    }

    private bool IsActiveAdmin(PublicIdentityId identityId)
    {
        return _membersById.TryGetValue(identityId, out var member)
            && member.IsActive
            && member.Role == ChannelRole.Admin;
    }

    private int CountActiveAdmins()
    {
        int count = 0;
        foreach (var m in _members)
        {
            if (m.Role == ChannelRole.Admin && m.IsActive)
            {
                count++;
            }
        }

        return count;
    }
}
