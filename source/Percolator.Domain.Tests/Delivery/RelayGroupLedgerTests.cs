using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Events;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Domain.Tests.TestDoubles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Tests.Delivery;

[TestFixture]
public class RelayGroupLedgerTests
{
    private FakeDateTimeProvider _timeProvider = null!;
    private FakeZkGroupVerifier _verifier = null!;
    private ChannelId _channelId;
    private PublicIdentityId _relayIdentityId;
    private EncryptedFieldBytes _title = null!;
    private EncryptedFieldBytes _timer = null!;
    private EncryptedFieldBytes _cred = null!;
    private ZkGroupPublicParams _dummyParams = null!;
    private ServerSecretParamsBytes _serverSecretParams = null!;

    private UuidCiphertextBytes _adminCipher = null!;
    private UuidCiphertextBytes _memberCipher = null!;
    private UuidCiphertextBytes _pendingCipher = null!;
    private UuidCiphertextBytes _outsiderCipher = null!;

    private ZkPresentationBytes _adminProof = null!;
    private ZkPresentationBytes _memberProof = null!;
    private ZkPresentationBytes _pendingProof = null!;
    private ZkPresentationBytes _outsiderProof = null!;

    private static UuidCiphertextBytes Cipher(byte seed)
    {
        var bytes = new byte[65];
        Array.Fill(bytes, seed);
        return UuidCiphertextBytes.FromBytesOwned(bytes);
    }

    private static ZkPresentationBytes Proof(byte seed) =>
        ZkPresentationBytes.FromBytesOwned(new[] { seed, seed, seed });

    [SetUp]
    public void SetUp()
    {
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
        _verifier = new FakeZkGroupVerifier();
        _channelId = ChannelId.New();
        _relayIdentityId = PublicIdentityId.New();

        _title = EncryptedFieldBytes.FromSpan(new byte[] { 1, 2, 3 });
        _timer = EncryptedFieldBytes.FromSpan(new byte[] { 4, 5, 6 });
        _cred = EncryptedFieldBytes.FromSpan(new byte[] { 7, 8, 9 });
        _dummyParams = ZkGroupPublicParams.FromSpan(new byte[] { 1, 2, 3 });
        _serverSecretParams = ServerSecretParamsBytes.FromSpan(new byte[] { 7, 7, 7 });

        _adminCipher = Cipher(1);
        _memberCipher = Cipher(2);
        _pendingCipher = Cipher(3);
        _outsiderCipher = Cipher(4);

        _adminProof = Proof(1);
        _memberProof = Proof(2);
        _pendingProof = Proof(3);
        _outsiderProof = Proof(4);

        _verifier.Register(_adminProof, _adminCipher);
        _verifier.Register(_memberProof, _memberCipher);
        _verifier.Register(_pendingProof, _pendingCipher);
        _verifier.Register(_outsiderProof, _outsiderCipher);
    }

    private RelayGroupLedger CreateGenesisWithPendingMember(ChannelRole pendingRole = ChannelRole.Member)
    {
        return RelayGroupLedger.CreateGenesis(
            _channelId,
            _relayIdentityId,
            _title,
            _timer,
            _cred,
            new[] { (_pendingCipher, pendingRole) },
            _dummyParams,
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider).Value!;
    }

    private RelayGroupLedger CreateLedgerWithActiveMember()
    {
        var ledger = CreateGenesisWithPendingMember();
        _timeProvider.Advance(TimeSpan.FromMinutes(1));
        ledger.CommitMutation(
            EpochNumber.Genesis,
            new RelayMutationDelta.AddPending(_memberCipher, ChannelRole.Member),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);
        _timeProvider.Advance(TimeSpan.FromMinutes(1));
        ledger.CommitMutation(
            new EpochNumber(1),
            new RelayMutationDelta.PromotePending(null),
            _memberProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);
        return ledger;
    }

    [Test]
    public void CreateGenesis_SeedsOnlyCreatorAsActiveAdmin_AndStampsPendingProvenance()
    {
        var ledger = CreateGenesisWithPendingMember();

        ledger.CurrentEpoch.Value.Should().Be(0);
        ledger.ActiveMembers.Should().ContainKey(_adminCipher);
        ledger.ActiveMembers.Count.Should().Be(1);
        ledger.ActiveMembers[_adminCipher].Role.Should().Be(ChannelRole.Admin);
        ledger.ActiveMembers[_adminCipher].JoinedAtEpoch.Should().Be(EpochNumber.Genesis);
        ledger.PendingMembers[_pendingCipher].AddedByCiphertext.Should().Be(_adminCipher);
        ledger.PendingMembers[_pendingCipher].InvitedAtUtc.Should().Be(_timeProvider.UtcNow);
    }

    [Test]
    public void CreateGenesis_WhenCreatorInPending_ReturnsCreatorCannotBePending()
    {
        var result = RelayGroupLedger.CreateGenesis(
            _channelId,
            _relayIdentityId,
            _title,
            _timer,
            null,
            new[] { (_adminCipher, ChannelRole.Member) },
            _dummyParams,
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("CREATOR_CANNOT_BE_PENDING");
    }

    [Test]
    public void CommitMutation_PromotePending_PreservesInvitedRole_AndStampsJoinedEpoch()
    {
        var ledger = CreateGenesisWithPendingMember(ChannelRole.Member);
        _timeProvider.Advance(TimeSpan.FromMinutes(5));

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            new RelayMutationDelta.PromotePending(_cred),
            _pendingProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsSuccess.Should().BeTrue();
        result.Value!.NewEpoch.Value.Should().Be(1);
        result.Value.ActorCiphertext.Should().Be(_pendingCipher);
        result.Value.TargetCiphertext.Should().Be(_pendingCipher);
        result.Value.NewRole.Should().Be(ChannelRole.Member);
        ledger.ActiveMembers[_pendingCipher].Role.Should().Be(ChannelRole.Member);
        ledger.ActiveMembers[_pendingCipher].JoinedAtEpoch.Value.Should().Be(1);
        ledger.ActiveMembers[_pendingCipher].EncryptedProfileCredential.Should().Be(_cred);
        ledger.PendingMembers.Should().NotContainKey(_pendingCipher);
        ledger.DomainEvents.OfType<EpochCommittedEvent>().Should().ContainSingle();
    }

    [Test]
    public void CommitMutation_NonAdminSetTitle_ReturnsUnauthorizedMutation()
    {
        var ledger = CreateLedgerWithActiveMember();
        var newTitle = EncryptedFieldBytes.FromSpan(new byte[] { 9, 9, 9 });

        var result = ledger.CommitMutation(
            ledger.CurrentEpoch,
            new RelayMutationDelta.SetTitle(newTitle),
            _memberProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_MUTATION");
        ledger.EncryptedTitle.Should().Be(_title);
    }

    [Test]
    public void CommitMutation_SetOwnProfileCredential_MutatesOnlyPresenterSlot()
    {
        var ledger = CreateLedgerWithActiveMember();
        var memberCred = EncryptedFieldBytes.FromSpan(new byte[] { 42, 43, 44 });

        var result = ledger.CommitMutation(
            ledger.CurrentEpoch,
            new RelayMutationDelta.SetOwnProfileCredential(memberCred),
            _memberProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TargetCiphertext.Should().Be(_memberCipher);
        ledger.ActiveMembers[_memberCipher].EncryptedProfileCredential.Should().Be(memberCred);
        ledger.ActiveMembers[_adminCipher].EncryptedProfileCredential.Should().Be(_cred);
    }

    [Test]
    public void CommitMutation_DeleteMember_SelfLeaveSucceeds_LastAdminDenied()
    {
        var ledger = CreateLedgerWithActiveMember();

        var selfLeave = ledger.CommitMutation(
            ledger.CurrentEpoch,
            new RelayMutationDelta.DeleteMember(_memberCipher),
            _memberProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        selfLeave.IsSuccess.Should().BeTrue();
        ledger.ActiveMembers.Should().NotContainKey(_memberCipher);

        var lastAdmin = ledger.CommitMutation(
            ledger.CurrentEpoch,
            new RelayMutationDelta.DeleteMember(_adminCipher),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        lastAdmin.IsFailure.Should().BeTrue();
        lastAdmin.Error!.Code.Should().Be("CANNOT_REMOVE_LAST_ADMIN");
    }

    [Test]
    public void CommitMutation_WhenBaseEpochStale_ReturnsEpochConflict()
    {
        var ledger = CreateLedgerWithActiveMember();

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            new RelayMutationDelta.SetTitle(EncryptedFieldBytes.FromSpan(new byte[] { 5, 5 })),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("EPOCH_CONFLICT");
    }

    [Test]
    public void CreateGenesis_SeedsEncryptedAvatarAndDescription()
    {
        var avatar = EncryptedFieldBytes.FromSpan(new byte[] { 8, 8, 8 });
        var description = EncryptedFieldBytes.FromSpan(new byte[] { 9, 9, 9 });

        var ledger = RelayGroupLedger.CreateGenesis(
            _channelId,
            _relayIdentityId,
            _title,
            _timer,
            _cred,
            Array.Empty<(UuidCiphertextBytes, ChannelRole)>(),
            _dummyParams,
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            avatar,
            description).Value!;

        ledger.EncryptedAvatar.Should().Be(avatar);
        ledger.EncryptedDescription.Should().Be(description);
    }

    [Test]
    public void CreateGenesis_WithoutProfile_LeavesAvatarAndDescriptionNull()
    {
        var ledger = CreateGenesisWithPendingMember();

        ledger.EncryptedAvatar.Should().BeNull();
        ledger.EncryptedDescription.Should().BeNull();
    }

    [Test]
    public void CommitMutation_SetAvatar_ByAdmin_UpdatesField_AndBumpsEpoch()
    {
        var ledger = CreateLedgerWithActiveMember();
        var epochBefore = ledger.CurrentEpoch;
        var avatar = EncryptedFieldBytes.FromSpan(new byte[] { 10, 11, 12 });

        var result = ledger.CommitMutation(
            epochBefore,
            new RelayMutationDelta.SetAvatar(avatar),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsSuccess.Should().BeTrue();
        result.Value!.NewEpoch.Value.Should().Be(epochBefore.Value + 1);
        ledger.EncryptedAvatar.Should().Be(avatar);
    }

    [Test]
    public void CommitMutation_SetAvatar_ByNonAdmin_ReturnsUnauthorizedMutation()
    {
        var ledger = CreateLedgerWithActiveMember();
        var avatar = EncryptedFieldBytes.FromSpan(new byte[] { 10, 11, 12 });

        var result = ledger.CommitMutation(
            ledger.CurrentEpoch,
            new RelayMutationDelta.SetAvatar(avatar),
            _memberProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_MUTATION");
        ledger.EncryptedAvatar.Should().BeNull();
    }

    [Test]
    public void CommitMutation_SetAvatar_WithNullField_ClearsAvatar()
    {
        var ledger = CreateLedgerWithActiveMember();
        ledger.CommitMutation(
            ledger.CurrentEpoch,
            new RelayMutationDelta.SetAvatar(EncryptedFieldBytes.FromSpan(new byte[] { 1 })),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);
        ledger.EncryptedAvatar.Should().NotBeNull();

        var result = ledger.CommitMutation(
            ledger.CurrentEpoch,
            new RelayMutationDelta.SetAvatar(null),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsSuccess.Should().BeTrue();
        ledger.EncryptedAvatar.Should().BeNull();
    }

    [Test]
    public void CommitMutation_SetDescription_ByAdmin_UpdatesField()
    {
        var ledger = CreateLedgerWithActiveMember();
        var description = EncryptedFieldBytes.FromSpan(new byte[] { 20, 21, 22 });

        var result = ledger.CommitMutation(
            ledger.CurrentEpoch,
            new RelayMutationDelta.SetDescription(description),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsSuccess.Should().BeTrue();
        ledger.EncryptedDescription.Should().Be(description);
    }

    [Test]
    public void CommitMutation_SetDescription_ByNonAdmin_ReturnsUnauthorizedMutation()
    {
        var ledger = CreateLedgerWithActiveMember();
        var description = EncryptedFieldBytes.FromSpan(new byte[] { 20, 21, 22 });

        var result = ledger.CommitMutation(
            ledger.CurrentEpoch,
            new RelayMutationDelta.SetDescription(description),
            _memberProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_MUTATION");
        ledger.EncryptedDescription.Should().BeNull();
    }

    [Test]
    public void VerifyAccess_EnforcesActiveForDispatch_AndActiveOrPendingForRead()
    {
        var ledger = CreateGenesisWithPendingMember();

        ledger.VerifyDispatchAccess(_adminProof, _serverSecretParams, _verifier, _timeProvider).IsSuccess.Should().BeTrue();
        ledger.VerifyDispatchAccess(_pendingProof, _serverSecretParams, _verifier, _timeProvider).Error!.Code.Should().Be("UNAUTHORIZED_DISPATCH");
        ledger.VerifyReadAccess(_pendingProof, _serverSecretParams, _verifier, _timeProvider).IsSuccess.Should().BeTrue();
        ledger.VerifyReadAccess(_outsiderProof, _serverSecretParams, _verifier, _timeProvider).Error!.Code.Should().Be("UNAUTHORIZED_READ");
    }
}
