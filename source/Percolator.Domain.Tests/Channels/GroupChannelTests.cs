using Percolator.Domain.Channels.Events;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Tests.TestDoubles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Tests.Channels;

[TestFixture]
public class GroupChannelTests
{
    private FakeDateTimeProvider _timeProvider = null!;
    private ICryptoEngine _cryptoEngine = null!;
    private PublicIdentityId _ownerId;
    private ChannelId _channelId;

    [SetUp]
    public void SetUp()
    {
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
        _cryptoEngine = new DeterministicCryptoEngine();
        _ownerId = PublicIdentityId.New();
        _channelId = ChannelId.New();
    }

    private GroupChannel CreateGroup(params PublicIdentityId[] initialInvitees)
    {
        return GroupChannel.CreateGenesis(
            _channelId,
            _ownerId,
            "Security Team",
            _timeProvider,
            initialInvitees: initialInvitees).Value;
    }

    private static ChannelMember ActiveMember(PublicIdentityId id, ChannelRole role, DateTimeOffset utcNow, EpochNumber? epoch = null)
    {
        return new ChannelMember(id, role, new MembershipState.Active(epoch ?? EpochNumber.Genesis, utcNow));
    }

    // --- Genesis ---

    [Test]
    public void CreateGenesis_CreatorIsActiveAdmin_AtGenesisEpoch()
    {
        var group = CreateGroup();

        group.CurrentEpoch.Should().Be(EpochNumber.Genesis);
        var creator = group.Members.Should().ContainSingle().Subject;
        creator.Id.Should().Be(_ownerId);
        creator.Role.Should().Be(ChannelRole.Admin);
        creator.IsActive.Should().BeTrue();
        creator.State.Should().BeOfType<MembershipState.Active>()
            .Which.JoinedAtEpoch.Should().Be(EpochNumber.Genesis);
    }

    [Test]
    public void CreateGenesis_WithInitialInvitees_AddsThemAsInvited_WithoutIncrementingEpoch()
    {
        var invitee1 = PublicIdentityId.New();
        var invitee2 = PublicIdentityId.New();

        var group = CreateGroup(invitee1, invitee2);

        group.CurrentEpoch.Value.Should().Be(0);
        group.ActiveMembers.Should().ContainSingle(m => m.Id == _ownerId);
        group.PendingMembers.Should().HaveCount(2);
        var invitee = group.PendingMembers.First(m => m.Id == invitee1);
        invitee.State.Should().BeOfType<MembershipState.Invited>()
            .Which.InvitedBy.Should().Be(_ownerId);
    }

    [Test]
    public void CreateGenesis_WhenInviteeIsCreator_SkipsDuplicate()
    {
        var group = CreateGroup(_ownerId);

        group.Members.Should().ContainSingle();
    }

    // --- InviteMember ---

    [Test]
    public void InviteMember_ByActiveAdmin_CreatesInvitedMember_IncrementsEpoch_AndEmitsEvent()
    {
        var group = CreateGroup();
        group.ClearDomainEvents();

        var inviteeId = PublicIdentityId.New();
        var result = group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Value.Should().Be(1);
        group.ActiveMembers.Should().NotContain(m => m.Id == inviteeId);
        var invitee = group.PendingMembers.Should().ContainSingle(m => m.Id == inviteeId).Subject;
        invitee.Role.Should().Be(ChannelRole.Member);

        var invitedEvent = group.DomainEvents.Should().ContainSingle(e => e is MemberInvitedEvent).Subject as MemberInvitedEvent;
        invitedEvent!.ChannelId.Should().Be(_channelId);
        invitedEvent.MemberId.Should().Be(inviteeId);
        invitedEvent.InvitedBy.Should().Be(_ownerId);
        invitedEvent.Role.Should().Be(ChannelRole.Member);
        invitedEvent.NewEpoch.Should().Be(group.CurrentEpoch);
    }

    [Test]
    public void InviteMember_ByNonAdmin_ReturnsUnauthorizedRoleError()
    {
        var group = CreateGroup();
        var member = PublicIdentityId.New();
        group.InviteMember(_ownerId, member, ChannelRole.Member, _timeProvider);
        group.PromotePendingMember(member, _timeProvider);

        var result = group.InviteMember(member, PublicIdentityId.New(), ChannelRole.Member, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_ROLE");
    }

    [Test]
    public void InviteMember_ByInvitedAdmin_ReturnsUnauthorizedRoleError()
    {
        var inviter = PublicIdentityId.New();
        var group = CreateGroup();
        group.InviteMember(_ownerId, inviter, ChannelRole.Admin, _timeProvider);

        // inviter is Invited (not Active) despite holding the Admin role
        var result = group.InviteMember(inviter, PublicIdentityId.New(), ChannelRole.Member, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_ROLE");
    }

    [Test]
    public void InviteMember_WhenInviteeAlreadyInvitedOrActive_ReturnsMemberAlreadyExistsError()
    {
        var group = CreateGroup();
        var inviteeId = PublicIdentityId.New();
        group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);

        var duplicateInvite = group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);
        duplicateInvite.IsFailure.Should().BeTrue();
        duplicateInvite.Error.Code.Should().Be("MEMBER_ALREADY_EXISTS");

        group.PromotePendingMember(inviteeId, _timeProvider);
        var activeReinvite = group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);
        activeReinvite.IsFailure.Should().BeTrue();
        activeReinvite.Error.Code.Should().Be("MEMBER_ALREADY_EXISTS");
    }

    [Test]
    public void InviteMember_WhenInviteePreviouslyDeclined_ReinvitesAndIncrementsEpoch()
    {
        var group = CreateGroup();
        var inviteeId = PublicIdentityId.New();
        group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);
        group.DeclineInvitation(inviteeId, _timeProvider);
        group.ClearDomainEvents();

        var epochBefore = group.CurrentEpoch;
        var result = group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Value.Should().Be(epochBefore.Value + 1);
        group.PendingMembers.Should().ContainSingle(m => m.Id == inviteeId);
        group.DomainEvents.Should().ContainSingle(e => e is MemberInvitedEvent);
    }

    [Test]
    public void InviteMember_WhenInviteePreviouslyExpired_ReinvitesSuccessfully()
    {
        var group = CreateGroup();
        var inviteeId = PublicIdentityId.New();
        group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);
        group.ExpireInvitation(inviteeId, _timeProvider);

        var result = group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.PendingMembers.Should().ContainSingle(m => m.Id == inviteeId);
    }

    // --- PromotePendingMember ---

    [Test]
    public void PromotePendingMember_WhenInvited_ActivatesMember_IncrementsEpoch_AndEmitsMemberJoinedEvent()
    {
        var group = CreateGroup();
        var inviteeId = PublicIdentityId.New();
        group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);
        group.ClearDomainEvents();

        var result = group.PromotePendingMember(inviteeId, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Value.Should().Be(2);
        var member = group.ActiveMembers.Should().ContainSingle(m => m.Id == inviteeId).Subject;
        member.State.Should().BeOfType<MembershipState.Active>()
            .Which.JoinedAtEpoch.Should().Be(group.CurrentEpoch);
        group.PendingMembers.Should().BeEmpty();

        var joinedEvent = group.DomainEvents.Should().ContainSingle(e => e is MemberJoinedEvent).Subject as MemberJoinedEvent;
        joinedEvent!.MemberId.Should().Be(inviteeId);
        joinedEvent.Role.Should().Be(ChannelRole.Member);
        joinedEvent.NewEpoch.Should().Be(group.CurrentEpoch);
    }

    [Test]
    public void PromotePendingMember_WhenNotInvited_ReturnsInvalidTransitionError()
    {
        var group = CreateGroup();

        var activeSelfPromote = group.PromotePendingMember(_ownerId, _timeProvider);
        activeSelfPromote.IsFailure.Should().BeTrue();
        activeSelfPromote.Error.Code.Should().Be("INVALID_MEMBERSHIP_TRANSITION");

        var unknown = group.PromotePendingMember(PublicIdentityId.New(), _timeProvider);
        unknown.IsFailure.Should().BeTrue();
        unknown.Error.Code.Should().Be("MEMBER_NOT_FOUND");
    }

    // --- DeclineInvitation ---

    [Test]
    public void DeclineInvitation_WhenInvited_MarksDeclined_IncrementsEpoch_AndEmitsEvent()
    {
        var group = CreateGroup();
        var inviteeId = PublicIdentityId.New();
        group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);
        group.ClearDomainEvents();

        var result = group.DeclineInvitation(inviteeId, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Value.Should().Be(2);
        var member = group.Members.Should().ContainSingle(m => m.Id == inviteeId).Subject;
        member.State.Should().BeOfType<MembershipState.Declined>();
        group.ActiveMembers.Should().NotContain(m => m.Id == inviteeId);
        group.PendingMembers.Should().BeEmpty();

        group.DomainEvents.Should().ContainSingle(e => e is MemberInvitationDeclinedEvent);
    }

    [Test]
    public void DeclineInvitation_WhenActive_ReturnsInvalidTransitionError()
    {
        var group = CreateGroup();

        var result = group.DeclineInvitation(_ownerId, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_MEMBERSHIP_TRANSITION");
    }

    // --- ExpireInvitation ---

    [Test]
    public void ExpireInvitation_WhenInvited_MarksExpired_WithoutIncrementingEpochOrEmittingEvents()
    {
        var group = CreateGroup();
        var inviteeId = PublicIdentityId.New();
        group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);
        group.ClearDomainEvents();

        var epochBefore = group.CurrentEpoch;
        var result = group.ExpireInvitation(inviteeId, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Should().Be(epochBefore);
        group.Members.Should().ContainSingle(m => m.Id == inviteeId)
            .Subject.State.Should().BeOfType<MembershipState.Expired>();
        group.DomainEvents.Should().BeEmpty();
    }

    [Test]
    public void ExpireInvitation_WhenNotInvited_ReturnsFailure()
    {
        var group = CreateGroup();

        var result = group.ExpireInvitation(_ownerId, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_MEMBERSHIP_TRANSITION");
    }

    // --- RemoveMember ---

    [Test]
    public void RemoveMember_ByAdmin_RemovesActiveMember_AdvancesEpoch_AndEmitsEvent()
    {
        var group = CreateGroup();
        var memberId = PublicIdentityId.New();
        group.InviteMember(_ownerId, memberId, ChannelRole.Member, _timeProvider);
        group.PromotePendingMember(memberId, _timeProvider);
        group.ClearDomainEvents();

        var result = group.RemoveMember(_ownerId, memberId, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Value.Should().Be(3);
        group.Members.Should().NotContain(m => m.Id == memberId);

        var removedEvent = group.DomainEvents.Should().ContainSingle(e => e is MemberRemovedEvent).Subject as MemberRemovedEvent;
        removedEvent!.MemberId.Should().Be(memberId);
        removedEvent.NewEpoch.Should().Be(group.CurrentEpoch);
    }

    [Test]
    public void RemoveMember_ByAdmin_CanRemoveInvitedMember()
    {
        var group = CreateGroup();
        var inviteeId = PublicIdentityId.New();
        group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);

        var result = group.RemoveMember(_ownerId, inviteeId, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.Members.Should().NotContain(m => m.Id == inviteeId);
    }

    [Test]
    public void RemoveMember_SelfLeave_ByActiveMember_Succeeds()
    {
        var group = CreateGroup();
        var memberId = PublicIdentityId.New();
        group.InviteMember(_ownerId, memberId, ChannelRole.Member, _timeProvider);
        group.PromotePendingMember(memberId, _timeProvider);

        var result = group.RemoveMember(memberId, memberId, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.Members.Should().NotContain(m => m.Id == memberId);
    }

    [Test]
    public void RemoveMember_SelfRemoval_ByInvitedMember_ReturnsUnauthorizedRoleError()
    {
        var group = CreateGroup();
        var inviteeId = PublicIdentityId.New();
        group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);

        var result = group.RemoveMember(inviteeId, inviteeId, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_ROLE");
    }

    [Test]
    public void RemoveMember_ByNonAdminOnOtherMember_ReturnsUnauthorizedRoleError()
    {
        var group = CreateGroup();
        var member1 = PublicIdentityId.New();
        var member2 = PublicIdentityId.New();
        group.InviteMember(_ownerId, member1, ChannelRole.Member, _timeProvider);
        group.PromotePendingMember(member1, _timeProvider);
        group.InviteMember(_ownerId, member2, ChannelRole.Member, _timeProvider);
        group.PromotePendingMember(member2, _timeProvider);

        var result = group.RemoveMember(member1, member2, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_ROLE");
    }

    [Test]
    public void RemoveMember_LastActiveAdmin_CannotBeRemoved_EvenBySelf()
    {
        var group = CreateGroup();

        var result = group.RemoveMember(_ownerId, _ownerId, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CANNOT_REMOVE_LAST_ADMIN");
    }

    [Test]
    public void RemoveMember_WhenMemberNotFound_ReturnsMemberNotFoundError()
    {
        var group = CreateGroup();

        var result = group.RemoveMember(_ownerId, PublicIdentityId.New(), _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MEMBER_NOT_FOUND");
    }

    // --- ChangeMemberRole ---

    [Test]
    public void ChangeMemberRole_ByActiveAdmin_PromotesMember_AndEmitsEvent()
    {
        var group = CreateGroup();
        var memberId = PublicIdentityId.New();
        group.InviteMember(_ownerId, memberId, ChannelRole.Member, _timeProvider);
        group.PromotePendingMember(memberId, _timeProvider);
        group.ClearDomainEvents();

        var result = group.ChangeMemberRole(_ownerId, memberId, ChannelRole.Admin, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.Members.First(m => m.Id == memberId).Role.Should().Be(ChannelRole.Admin);
        group.DomainEvents.Should().ContainSingle(e => e is ChannelMemberRoleChangedEvent);
    }

    [Test]
    public void ChangeMemberRole_OnInvitedMember_ReturnsMemberNotActiveError()
    {
        var group = CreateGroup();
        var inviteeId = PublicIdentityId.New();
        group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);

        var result = group.ChangeMemberRole(_ownerId, inviteeId, ChannelRole.Admin, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MEMBER_NOT_ACTIVE");
    }

    [Test]
    public void ChangeMemberRole_DemotingLastActiveAdmin_ReturnsError()
    {
        var group = CreateGroup();

        var result = group.ChangeMemberRole(_ownerId, _ownerId, ChannelRole.Member, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("LAST_ADMIN_CANNOT_BE_DEMOTED");
    }

    // --- RenameGroup ---

    [Test]
    public void RenameGroup_ByActiveAdmin_UpdatesTitle_AdvancesEpoch_AndEmitsGroupRenamedEvent()
    {
        var group = CreateGroup();
        group.ClearDomainEvents();

        var result = group.RenameGroup(_ownerId, "Updated Title", _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.Name.Should().Be("Updated Title");
        group.CurrentEpoch.Value.Should().Be(1);

        var renamedEvent = group.DomainEvents.Should().ContainSingle(e => e is GroupRenamedEvent).Subject as GroupRenamedEvent;
        renamedEvent!.NewTitle.Should().Be("Updated Title");
        renamedEvent.ActorId.Should().Be(_ownerId);
    }

    [Test]
    public void RenameGroup_ByNonAdmin_ReturnsUnauthorizedRoleError()
    {
        var group = CreateGroup();
        var memberId = PublicIdentityId.New();
        group.InviteMember(_ownerId, memberId, ChannelRole.Member, _timeProvider);
        group.PromotePendingMember(memberId, _timeProvider);

        var result = group.RenameGroup(memberId, "Malicious Rename", _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_ROLE");
        group.Name.Should().Be("Security Team");
    }

    [Test]
    public void RenameGroup_WithEmptyTitle_ReturnsInvalidNameError()
    {
        var group = CreateGroup();

        var result = group.RenameGroup(_ownerId, "   ", _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_NAME");
    }

    // --- Group profile (avatar + description) ---

    private static GroupAvatarState.Custom CustomAvatar(byte seed = 0xAB) =>
        new(new EncryptedGroupAvatar([seed, seed, seed, seed], 1234, "image/png", 64, 64));

    [Test]
    public void SetAvatar_ByActiveAdmin_UpdatesAvatar_AdvancesEpoch_AndEmitsEvent()
    {
        var group = CreateGroup();
        group.ClearDomainEvents();
        var avatar = CustomAvatar();

        var result = group.SetAvatar(_ownerId, avatar, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.Avatar.Should().Be(avatar);
        group.CurrentEpoch.Value.Should().Be(1);
        var evt = group.DomainEvents.Should().ContainSingle(e => e is GroupAvatarChangedEvent).Subject as GroupAvatarChangedEvent;
        evt!.ActorId.Should().Be(_ownerId);
        evt.NewAvatar.Should().Be(avatar);
    }

    [Test]
    public void SetAvatar_ByNonAdmin_ReturnsUnauthorizedRoleError()
    {
        var group = CreateGroup();
        var memberId = PublicIdentityId.New();
        group.InviteMember(_ownerId, memberId, ChannelRole.Member, _timeProvider);
        group.PromotePendingMember(memberId, _timeProvider);

        var result = group.SetAvatar(memberId, CustomAvatar(), _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_ROLE");
        group.Avatar.Should().BeOfType<GroupAvatarState.None>();
    }

    [Test]
    public void SetAvatar_WhenUnchanged_DoesNotAdvanceEpoch()
    {
        var group = CreateGroup();
        var avatar = CustomAvatar();
        group.SetAvatar(_ownerId, avatar, _timeProvider);
        var epochAfterFirst = group.CurrentEpoch;
        group.ClearDomainEvents();

        var result = group.SetAvatar(_ownerId, CustomAvatar(), _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Should().Be(epochAfterFirst);
        group.DomainEvents.Should().BeEmpty("an identical avatar is a no-op");
    }

    [Test]
    public void SetAvatar_ToNone_ClearsCustomAvatar()
    {
        var group = CreateGroup();
        group.SetAvatar(_ownerId, CustomAvatar(), _timeProvider);
        group.ClearDomainEvents();

        var result = group.SetAvatar(_ownerId, new GroupAvatarState.None(), _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.Avatar.Should().BeOfType<GroupAvatarState.None>();
        group.DomainEvents.Should().ContainSingle(e => e is GroupAvatarChangedEvent);
    }

    [Test]
    public void SetDescription_ByActiveAdmin_UpdatesDescription_AdvancesEpoch_AndEmitsEvent()
    {
        var group = CreateGroup();
        group.ClearDomainEvents();
        var description = GroupDescription.Create("Engineering announcements only").Value!;

        var result = group.SetDescription(_ownerId, description, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.Description.Should().Be(description);
        group.CurrentEpoch.Value.Should().Be(1);
        var evt = group.DomainEvents.Should().ContainSingle(e => e is GroupDescriptionChangedEvent).Subject as GroupDescriptionChangedEvent;
        evt!.ActorId.Should().Be(_ownerId);
        evt.NewDescription.Should().Be(description);
    }

    [Test]
    public void SetDescription_ByNonAdmin_ReturnsUnauthorizedRoleError()
    {
        var group = CreateGroup();
        var memberId = PublicIdentityId.New();
        group.InviteMember(_ownerId, memberId, ChannelRole.Member, _timeProvider);
        group.PromotePendingMember(memberId, _timeProvider);

        var result = group.SetDescription(memberId, GroupDescription.Create("nope").Value!, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_ROLE");
        group.Description.Should().BeNull();
    }

    [Test]
    public void SetDescription_ToNull_ClearsDescription_AndIdenticalSetIsNoOp()
    {
        var group = CreateGroup();
        group.SetDescription(_ownerId, GroupDescription.Create("to clear").Value!, _timeProvider);
        group.ClearDomainEvents();

        var cleared = group.SetDescription(_ownerId, null, _timeProvider);
        cleared.IsSuccess.Should().BeTrue();
        group.Description.Should().BeNull();
        group.DomainEvents.Should().ContainSingle(e => e is GroupDescriptionChangedEvent);
        group.ClearDomainEvents();

        var epochAfterClear = group.CurrentEpoch;
        var repeat = group.SetDescription(_ownerId, null, _timeProvider);
        repeat.IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Should().Be(epochAfterClear);
        group.DomainEvents.Should().BeEmpty();
    }

    [Test]
    public void GroupDescription_Create_ValidatesTrimBoundsAndNull()
    {
        GroupDescription.Create(null).IsFailure.Should().BeTrue();
        GroupDescription.Create("   ").IsFailure.Should().BeTrue();
        GroupDescription.Create(new string('x', GroupDescription.MaxLength + 1)).IsFailure.Should().BeTrue();

        var ok = GroupDescription.Create("  padded  ");
        ok.IsSuccess.Should().BeTrue();
        ok.Value!.Value.Should().Be("padded");
    }

    // --- AppendPayload ---

    [Test]
    public void AppendPayload_ByActiveMember_AppendsWithoutChangingEpoch()
    {
        var group = CreateGroup();

        var payload = new ChannelPayload(
            PayloadId.New(),
            group.Id,
            _ownerId,
            DeviceId.Primary,
            new byte[] { 1, 2, 3 },
            _timeProvider.UtcNow);

        var result = group.AppendPayload(payload, _timeProvider);

        result.IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Value.Should().Be(0);
        group.DomainEvents.Should().ContainSingle(e => e is PayloadAppendedEvent);
    }

    [Test]
    public void AppendPayload_ByInvitedMember_ReturnsSenderNotMemberError()
    {
        var group = CreateGroup();
        var inviteeId = PublicIdentityId.New();
        group.InviteMember(_ownerId, inviteeId, ChannelRole.Member, _timeProvider);

        var payload = new ChannelPayload(
            PayloadId.New(),
            group.Id,
            inviteeId,
            DeviceId.Primary,
            new byte[] { 1, 2, 3 },
            _timeProvider.UtcNow);

        var result = group.AppendPayload(payload, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SENDER_NOT_MEMBER");
    }

    // --- Rebase / Rehydrate ---

    [Test]
    public void Rebase_WhenConflictOccurs_ReplacesLocalEpochAndRoster()
    {
        var group = CreateGroup();

        var remoteMember = ActiveMember(PublicIdentityId.New(), ChannelRole.Member, _timeProvider.UtcNow);
        var latestEpoch = new EpochNumber(5);

        var rebaseResult = group.Rebase(latestEpoch, [ActiveMember(_ownerId, ChannelRole.Admin, _timeProvider.UtcNow), remoteMember], _cryptoEngine, _timeProvider);

        rebaseResult.IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Should().Be(latestEpoch);
        group.Members.Should().HaveCount(2);
    }

    [Test]
    public void Rebase_WhenEpochRollbackOrNoActiveAdmin_ReturnsFailure()
    {
        var group = CreateGroup();

        group.RenameGroup(_ownerId, "Updated", _timeProvider);
        group.CurrentEpoch.Value.Should().Be(1);

        var rollbackResult = group.Rebase(EpochNumber.Genesis, [ActiveMember(_ownerId, ChannelRole.Admin, _timeProvider.UtcNow)], _cryptoEngine, _timeProvider);
        rollbackResult.IsFailure.Should().BeTrue();
        rollbackResult.Error.Code.Should().Be("EPOCH_ROLLBACK_NOT_ALLOWED");

        var invitedAdmin = new ChannelMember(_ownerId, ChannelRole.Admin, new MembershipState.Invited(PublicIdentityId.New(), _timeProvider.UtcNow));
        var noAdminResult = group.Rebase(new EpochNumber(2), [invitedAdmin], _cryptoEngine, _timeProvider);
        noAdminResult.IsFailure.Should().BeTrue();
        noAdminResult.Error.Code.Should().Be("NO_ADMIN_IN_ROSTER");
    }

    [Test]
    public void Rehydrate_WithoutActiveAdmin_Throws()
    {
        var invitedAdmin = new ChannelMember(_ownerId, ChannelRole.Admin, new MembershipState.Invited(PublicIdentityId.New(), _timeProvider.UtcNow));

        var act = () => GroupChannel.Rehydrate(
            _channelId,
            "Security Team",
            EpochNumber.Genesis,
            _timeProvider.UtcNow,
            _timeProvider.UtcNow,
            [invitedAdmin]);

        act.Should().Throw<ArgumentException>().WithMessage("*active admin*");
    }

    [Test]
    public void Rehydrate_WithMixedStates_PreservesMembershipStates()
    {
        var active = ActiveMember(_ownerId, ChannelRole.Admin, _timeProvider.UtcNow);
        var invitee = new ChannelMember(PublicIdentityId.New(), ChannelRole.Member, new MembershipState.Invited(_ownerId, _timeProvider.UtcNow));
        var declined = new ChannelMember(PublicIdentityId.New(), ChannelRole.Member, new MembershipState.Declined(_timeProvider.UtcNow));

        var group = GroupChannel.Rehydrate(
            _channelId,
            "Security Team",
            new EpochNumber(3),
            _timeProvider.UtcNow,
            _timeProvider.UtcNow,
            [active, invitee, declined]);

        group.ActiveMembers.Should().ContainSingle(m => m.Id == _ownerId);
        group.PendingMembers.Should().ContainSingle(m => m.Id == invitee.Id);
        group.Members.Should().HaveCount(3);
    }

    [Test]
    public void PromotedAdmin_CanInvitePostGenesisMember_And_EvictOriginalCreator()
    {
        var group = CreateGroup();
        var peer2 = PublicIdentityId.New();
        var peer4 = PublicIdentityId.New();

        group.InviteMember(_ownerId, peer2, ChannelRole.Member, _timeProvider).IsSuccess.Should().BeTrue();
        group.PromotePendingMember(peer2, _timeProvider).IsSuccess.Should().BeTrue();
        group.ChangeMemberRole(_ownerId, peer2, ChannelRole.Admin, _timeProvider).IsSuccess.Should().BeTrue();

        group.InviteMember(peer2, peer4, ChannelRole.Member, _timeProvider).IsSuccess.Should().BeTrue();
        group.RemoveMember(peer2, _ownerId, _timeProvider).IsSuccess.Should().BeTrue();

        group.ActiveMembers.Select(m => m.Id).Should().BeEquivalentTo(new[] { peer2 });
        group.PendingMembers.Select(m => m.Id).Should().BeEquivalentTo(new[] { peer4 });
    }

    [Test]
    public void UpdateMemberProfileCredential_And_Rebase_PreservesCredential()
    {
        var cred1 = CreateSignedCredential(_channelId, _ownerId, new byte[32], 1);
        var group = GroupChannel.CreateGenesis(_channelId, _ownerId, "Security Team", cred1, _cryptoEngine, _timeProvider).Value!;

        var cred2 = CreateSignedCredential(_channelId, _ownerId, Enumerable.Repeat((byte)7, 32).ToArray(), 2);
        group.UpdateMemberProfileCredential(_ownerId, cred2, _cryptoEngine, _timeProvider).IsSuccess.Should().BeTrue();
        group.CurrentEpoch.Value.Should().Be(1);
        group.DomainEvents.Should().ContainSingle(e => e is MemberProfileUpdatedEvent);
        var updatedEvent = (MemberProfileUpdatedEvent)group.DomainEvents.Single(e => e is MemberProfileUpdatedEvent);
        updatedEvent.ChannelId.Should().Be(_channelId);
        updatedEvent.MemberId.Should().Be(_ownerId);
        updatedEvent.ProfileRevision.Should().Be(2);
        updatedEvent.Epoch.Should().Be(new EpochNumber(1));

        var rebasedMemberWithoutCred = ActiveMember(_ownerId, ChannelRole.Admin, _timeProvider.UtcNow);
        group.Rebase(new EpochNumber(2), new[] { rebasedMemberWithoutCred }, _cryptoEngine, _timeProvider).IsSuccess.Should().BeTrue();
        group.ActiveMembers.Single(m => m.Id == _ownerId).ProfileCredential.Should().BeNull();
        cred2.IsDisposed.Should().BeTrue();
    }

    [Test]
    public void Rebase_WhenDuplicateMemberOrExceedsCapacity_ReturnsFailureWithoutMutatingState()
    {
        var group = CreateGroup();

        var duplicateResult = group.Rebase(
            new EpochNumber(1),
            [
                ActiveMember(_ownerId, ChannelRole.Admin, _timeProvider.UtcNow),
                ActiveMember(_ownerId, ChannelRole.Member, _timeProvider.UtcNow)
            ],
            _cryptoEngine,
            _timeProvider);
        duplicateResult.IsFailure.Should().BeTrue();
        duplicateResult.Error.Code.Should().Be("DUPLICATE_MEMBER");
        group.CurrentEpoch.Should().Be(EpochNumber.Genesis);

        var oversized = new List<ChannelMember> { ActiveMember(_ownerId, ChannelRole.Admin, _timeProvider.UtcNow) };
        for (int i = 0; i < GroupChannel.MaxGroupMembers; i++)
        {
            oversized.Add(ActiveMember(PublicIdentityId.New(), ChannelRole.Member, _timeProvider.UtcNow));
        }

        var capacityResult = group.Rebase(new EpochNumber(1), oversized, _cryptoEngine, _timeProvider);
        capacityResult.IsFailure.Should().BeTrue();
        capacityResult.Error.Code.Should().Be("MAX_GROUP_CAPACITY_EXCEEDED");
        group.CurrentEpoch.Should().Be(EpochNumber.Genesis);
    }

    [Test]
    public void ChannelMember_WhenNonActiveWithCredential_ThrowsArgumentException()
    {
        var cred = CreateSignedCredential(_channelId, _ownerId, new byte[32], 1);
        var act = () => new ChannelMember(
            _ownerId,
            ChannelRole.Member,
            new MembershipState.Invited(PublicIdentityId.New(), _timeProvider.UtcNow),
            cred);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("profileCredential");
    }

    [Test]
    public void CredentialVerification_WhenSignatureInvalid_RejectsWithoutMutatingState()
    {
        var invalidCrypto = new DeterministicCryptoEngine { SignaturesAlwaysValid = false };
        var cred = CreateSignedCredential(ChannelId.New(), _ownerId, new byte[32], 1);

        var genesisResult = GroupChannel.CreateGenesis(_channelId, _ownerId, "Security Team", cred, invalidCrypto, _timeProvider);
        genesisResult.IsFailure.Should().BeTrue();
        genesisResult.Error.Code.Should().Be("INVALID_CREDENTIAL_SIGNATURE");

        var inviteeId = PublicIdentityId.New();
        var group = CreateGroup(inviteeId);
        var promoteResult = group.PromotePendingMember(inviteeId, cred, invalidCrypto, _timeProvider);
        promoteResult.IsFailure.Should().BeTrue();
        promoteResult.Error.Code.Should().Be("INVALID_CREDENTIAL_SIGNATURE");
        group.Members.Single(m => m.Id == inviteeId).IsInvited.Should().BeTrue();

        var updateResult = group.UpdateMemberProfileCredential(_ownerId, cred, invalidCrypto, _timeProvider);
        updateResult.IsFailure.Should().BeTrue();
        updateResult.Error.Code.Should().Be("INVALID_CREDENTIAL_SIGNATURE");
        group.CurrentEpoch.Should().Be(EpochNumber.Genesis);

        var memberWithBadCred = new ChannelMember(_ownerId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, _timeProvider.UtcNow), cred);
        var rebaseResult = group.Rebase(new EpochNumber(2), [memberWithBadCred], invalidCrypto, _timeProvider);
        rebaseResult.IsFailure.Should().BeTrue();
        rebaseResult.Error.Code.Should().Be("INVALID_CREDENTIAL_SIGNATURE");
        group.CurrentEpoch.Should().Be(EpochNumber.Genesis);
    }

    [Test]
    public void UpdateMemberProfileCredential_WhenRevisionDowngraded_ReturnsStaleProfileRevision()
    {
        var cred2 = CreateSignedCredential(_channelId, _ownerId, new byte[32], 2);
        var group = GroupChannel.CreateGenesis(_channelId, _ownerId, "Security Team", cred2, _cryptoEngine, _timeProvider).Value!;

        var cred1 = CreateSignedCredential(_channelId, _ownerId, Enumerable.Repeat((byte)7, 32).ToArray(), 1);
        var result = group.UpdateMemberProfileCredential(_ownerId, cred1, _cryptoEngine, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("STALE_PROFILE_REVISION");
        group.ActiveMembers.Single(m => m.Id == _ownerId).ProfileCredential.Should().BeSameAs(cred2);
    }

    private GroupMemberProfileCredential CreateSignedCredential(
        ChannelId channelId,
        PublicIdentityId memberId,
        byte[] profileKey,
        uint revision)
    {
        var (privateKey, publicKey) = _cryptoEngine.GenerateEphemeralKeyPair();
        var identityKey = Percolator.Domain.Identities.ValueObjects.IdentityKey.FromSpan(publicKey.Span);
        return GroupMemberProfileCredential.CreateSigned(
            channelId,
            memberId,
            profileKey,
            identityKey,
            privateKey.Span,
            revision,
            _cryptoEngine);
    }
}
