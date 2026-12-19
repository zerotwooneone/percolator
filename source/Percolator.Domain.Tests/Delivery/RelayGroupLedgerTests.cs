using Percolator.Domain.Channels.ValueObjects;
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
    private EncryptedEntriesBlob _dummyBlob = null!;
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

    private static ZkPresentationBytes Proof(byte seed)
    {
        return ZkPresentationBytes.FromBytesOwned(new byte[] { seed, seed, seed });
    }

    [SetUp]
    public void SetUp()
    {
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
        _verifier = new FakeZkGroupVerifier();
        _channelId = ChannelId.New();
        _relayIdentityId = PublicIdentityId.New();

        _dummyBlob = EncryptedEntriesBlob.FromSpan(new byte[] { 10, 20, 30 });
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

    private RelayGroupLedger CreateLedger()
    {
        // Genesis: admin is the creator (admin + active), member is active, pendingCipher is pending.
        return RelayGroupLedger.CreateGenesis(
            _channelId,
            _relayIdentityId,
            _dummyBlob,
            _dummyParams,
            adminUuidCiphertexts: new HashSet<UuidCiphertextBytes> { _adminCipher },
            activeUuidCiphertexts: new HashSet<UuidCiphertextBytes> { _adminCipher, _memberCipher },
            pendingUuidCiphertexts: new HashSet<UuidCiphertextBytes> { _pendingCipher },
            creatorPresentation: _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider).Value;
    }

    private static IReadOnlySet<UuidCiphertextBytes> Set(params UuidCiphertextBytes[] ciphers)
        => new HashSet<UuidCiphertextBytes>(ciphers);

    [Test]
    public void CreateGenesis_WithVerifiedCreatorInRoleSets_SucceedsAtEpochZero()
    {
        var ledger = CreateLedger();

        ledger.CurrentEpoch.Value.Should().Be(0);
        ledger.EncryptedRosterBlob.Should().Be(_dummyBlob);
        ledger.PublicParams.Should().Be(_dummyParams);
        ledger.AdminUuidCiphertexts.Should().BeEquivalentTo(new[] { _adminCipher });
        ledger.ActiveUuidCiphertexts.Should().BeEquivalentTo(new[] { _adminCipher, _memberCipher });
        ledger.PendingUuidCiphertexts.Should().BeEquivalentTo(new[] { _pendingCipher });
    }

    [Test]
    public void Ledger_DoesNotExposeRoutingTokenState()
    {
        // Signal §8.3 transient fan-out: the ledger is blind and never persists routing tokens.
        typeof(RelayGroupLedger).GetProperties()
            .Select(p => p.Name)
            .Should().NotContain(name => name.Contains("RoutingToken"));

        typeof(RelayGroupLedger).GetMethods()
            .SelectMany(m => m.GetParameters())
            .Select(p => p.ParameterType.Name)
            .Should().NotContain(name => name.Contains("BlindedRoutingToken"));
    }

    [Test]
    public void CreateGenesis_WithInvalidChannelId_ReturnsError()
    {
        var result = RelayGroupLedger.CreateGenesis(
            default,
            _relayIdentityId,
            _dummyBlob,
            _dummyParams,
            Set(_adminCipher),
            Set(_adminCipher),
            Set(),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_CHANNEL_ID");
    }

    [Test]
    public void CreateGenesis_WithInvalidCreatorPresentation_ReturnsInvalidProofError()
    {
        _verifier.AlwaysValid = false;

        var result = RelayGroupLedger.CreateGenesis(
            _channelId,
            _relayIdentityId,
            _dummyBlob,
            _dummyParams,
            Set(_adminCipher),
            Set(_adminCipher),
            Set(),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_ZK_PROOF");
    }

    [Test]
    public void CreateGenesis_WhenCreatorNotInAdminSet_ReturnsCreatorNotInRoleSets()
    {
        // Creator verifies as admin cipher, but the admin set contains only the outsider.
        var result = RelayGroupLedger.CreateGenesis(
            _channelId,
            _relayIdentityId,
            _dummyBlob,
            _dummyParams,
            Set(_outsiderCipher),
            Set(_adminCipher, _outsiderCipher),
            Set(),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CREATOR_NOT_IN_ROLE_SETS");
    }

    [Test]
    public void CreateGenesis_WhenCreatorNotInActiveSet_ReturnsCreatorNotInRoleSets()
    {
        var result = RelayGroupLedger.CreateGenesis(
            _channelId,
            _relayIdentityId,
            _dummyBlob,
            _dummyParams,
            Set(_adminCipher),
            Set(_memberCipher),
            Set(),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CREATOR_NOT_IN_ROLE_SETS");
    }

    [Test]
    public void CreateGenesis_WithEmptyAdminSet_ReturnsEmptyAdminSet()
    {
        var result = RelayGroupLedger.CreateGenesis(
            _channelId,
            _relayIdentityId,
            _dummyBlob,
            _dummyParams,
            Set(),
            Set(_adminCipher),
            Set(),
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("EMPTY_ADMIN_SET");
    }

    [Test]
    public void CommitMutation_AdminMutationByAdmin_ReplacesRoleSetsAndAdvancesEpoch()
    {
        var ledger = CreateLedger();
        ledger.ClearDomainEvents();
        var newBlob = EncryptedEntriesBlob.FromSpan(new byte[] { 40, 50 });

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.AddPending,
            newBlob,
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            newAdminUuidCiphertexts: Set(_adminCipher),
            newActiveUuidCiphertexts: Set(_adminCipher, _memberCipher),
            newPendingUuidCiphertexts: Set(_pendingCipher, _outsiderCipher));

        result.IsSuccess.Should().BeTrue();
        ledger.CurrentEpoch.Value.Should().Be(1);
        ledger.EncryptedRosterBlob.Should().Be(newBlob);
        ledger.PendingUuidCiphertexts.Should().BeEquivalentTo(new[] { _pendingCipher, _outsiderCipher });
        ledger.DomainEvents.Should().ContainSingle(e => e is EpochCommittedEvent);
    }

    [Test]
    public void CommitMutation_AdminMutationByNonAdminActiveMember_ReturnsUnauthorized()
    {
        var ledger = CreateLedger();

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.DeleteMember,
            _dummyBlob,
            _memberProof,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            newAdminUuidCiphertexts: Set(_adminCipher),
            newActiveUuidCiphertexts: Set(_adminCipher),
            newPendingUuidCiphertexts: Set());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_MUTATION");
        ledger.CurrentEpoch.Value.Should().Be(0);
    }

    [Test]
    public void CommitMutation_AdminMutationByPendingMember_ReturnsUnauthorized()
    {
        var ledger = CreateLedger();

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.ModifyTitle,
            _dummyBlob,
            _pendingProof,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            newAdminUuidCiphertexts: Set(_adminCipher),
            newActiveUuidCiphertexts: Set(_adminCipher, _memberCipher),
            newPendingUuidCiphertexts: Set(_pendingCipher));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_MUTATION");
    }

    [Test]
    public void CommitMutation_AdminMutationWithEmptyReplacementAdminSet_ReturnsEmptyAdminSet()
    {
        var ledger = CreateLedger();

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.DeleteMember,
            _dummyBlob,
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            newAdminUuidCiphertexts: Set(),
            newActiveUuidCiphertexts: Set(_memberCipher),
            newPendingUuidCiphertexts: Set());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("EMPTY_ADMIN_SET");
    }

    [Test]
    public void CommitMutation_AdminMutationWithoutRoleSets_ReturnsMissingRoleSets()
    {
        var ledger = CreateLedger();

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.ModifyTitle,
            _dummyBlob,
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MISSING_ROLE_SETS");
    }

    [Test]
    public void CommitMutation_PromotePending_MovesPresenterFromPendingToActive()
    {
        var ledger = CreateLedger();

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.PromotePending,
            _dummyBlob,
            _pendingProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsSuccess.Should().BeTrue();
        ledger.ActiveUuidCiphertexts.Should().Contain(_pendingCipher);
        ledger.PendingUuidCiphertexts.Should().NotContain(_pendingCipher);
        ledger.CurrentEpoch.Value.Should().Be(1);
    }

    [Test]
    public void CommitMutation_PromotePending_CannotElevateToAdminOrTouchOthers()
    {
        var ledger = CreateLedger();

        // Malicious pending member supplies role sets attempting self-elevation to admin and eviction of others.
        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.PromotePending,
            _dummyBlob,
            _pendingProof,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            newAdminUuidCiphertexts: Set(_pendingCipher),
            newActiveUuidCiphertexts: Set(_pendingCipher),
            newPendingUuidCiphertexts: Set());

        result.IsSuccess.Should().BeTrue();
        ledger.AdminUuidCiphertexts.Should().BeEquivalentTo(new[] { _adminCipher }, "caller-supplied role sets must be ignored for self-service mutations");
        ledger.ActiveUuidCiphertexts.Should().BeEquivalentTo(new[] { _adminCipher, _memberCipher, _pendingCipher });
        ledger.PendingUuidCiphertexts.Should().BeEmpty();
    }

    [Test]
    public void CommitMutation_PromotePendingByNonPendingMember_ReturnsUnauthorized()
    {
        var ledger = CreateLedger();

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.PromotePending,
            _dummyBlob,
            _memberProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_MUTATION");
    }

    [Test]
    public void CommitMutation_PromotePendingByOutsider_ReturnsUnauthorized()
    {
        var ledger = CreateLedger();

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.PromotePending,
            _dummyBlob,
            _outsiderProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_MUTATION");
    }

    [Test]
    public void CommitMutation_DeletePending_RemovesPresenterFromPendingOnly()
    {
        var ledger = CreateLedger();

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.DeletePending,
            _dummyBlob,
            _pendingProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsSuccess.Should().BeTrue();
        ledger.PendingUuidCiphertexts.Should().BeEmpty();
        ledger.ActiveUuidCiphertexts.Should().BeEquivalentTo(new[] { _adminCipher, _memberCipher });
        ledger.AdminUuidCiphertexts.Should().BeEquivalentTo(new[] { _adminCipher });
    }

    [Test]
    public void CommitMutation_WithMismatchedBaseEpoch_ReturnsEpochConflict()
    {
        var ledger = CreateLedger();

        var result = ledger.CommitMutation(
            new EpochNumber(5),
            GroupLedgerMutationKind.PromotePending,
            _dummyBlob,
            _pendingProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("EPOCH_CONFLICT");
        ledger.CurrentEpoch.Value.Should().Be(0);
    }

    [Test]
    public void CommitMutation_WithInvalidPresentation_ReturnsInvalidProofError()
    {
        var ledger = CreateLedger();
        _verifier.AlwaysValid = false;

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.PromotePending,
            _dummyBlob,
            _pendingProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_ZK_PROOF");
        ledger.CurrentEpoch.Value.Should().Be(0);
    }

    [Test]
    public void VerifyDispatchAccess_ByActiveMember_Succeeds()
    {
        var ledger = CreateLedger();

        ledger.VerifyDispatchAccess(_memberProof, _serverSecretParams, _verifier, _timeProvider)
            .IsSuccess.Should().BeTrue();
    }

    [Test]
    public void VerifyDispatchAccess_ByPendingMember_ReturnsUnauthorized()
    {
        var ledger = CreateLedger();

        var result = ledger.VerifyDispatchAccess(_pendingProof, _serverSecretParams, _verifier, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_DISPATCH");
    }

    [Test]
    public void VerifyDispatchAccess_ByOutsider_ReturnsUnauthorized()
    {
        var ledger = CreateLedger();

        var result = ledger.VerifyDispatchAccess(_outsiderProof, _serverSecretParams, _verifier, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_DISPATCH");
    }

    [Test]
    public void VerifyDispatchAccess_WithInvalidPresentation_ReturnsInvalidProofError()
    {
        var ledger = CreateLedger();
        _verifier.AlwaysValid = false;

        var result = ledger.VerifyDispatchAccess(_memberProof, _serverSecretParams, _verifier, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_ZK_PROOF");
    }

    [Test]
    public void VerifyReadAccess_ByActiveMember_Succeeds()
    {
        var ledger = CreateLedger();

        ledger.VerifyReadAccess(_memberProof, _serverSecretParams, _verifier, _timeProvider)
            .IsSuccess.Should().BeTrue();
    }

    [Test]
    public void VerifyReadAccess_ByPendingMember_Succeeds()
    {
        var ledger = CreateLedger();

        ledger.VerifyReadAccess(_pendingProof, _serverSecretParams, _verifier, _timeProvider)
            .IsSuccess.Should().BeTrue();
    }

    [Test]
    public void VerifyReadAccess_ByOutsider_ReturnsUnauthorized()
    {
        var ledger = CreateLedger();

        var result = ledger.VerifyReadAccess(_outsiderProof, _serverSecretParams, _verifier, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_READ");
    }

    [Test]
    public void VerifyDispatchAccess_AfterPromotion_PendingMemberCanDispatch()
    {
        var ledger = CreateLedger();

        ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.PromotePending,
            _dummyBlob,
            _pendingProof,
            _serverSecretParams,
            _verifier,
            _timeProvider).IsSuccess.Should().BeTrue();

        ledger.VerifyDispatchAccess(_pendingProof, _serverSecretParams, _verifier, _timeProvider)
            .IsSuccess.Should().BeTrue();
    }

    [Test]
    public void CommitMutation_ModifyRole_AdminSucceeds_NonAdminAndInvalidRoleSetsFail()
    {
        var ledger = CreateLedger();

        // Non-admin presenter -> UNAUTHORIZED_MUTATION
        var nonAdminResult = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.ModifyRole,
            _dummyBlob,
            _memberProof,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            Set(_adminCipher, _memberCipher),
            Set(_adminCipher, _memberCipher),
            Set(_pendingCipher));
        nonAdminResult.IsFailure.Should().BeTrue();
        nonAdminResult.Error.Code.Should().Be("UNAUTHORIZED_MUTATION");

        // Admin not in active set -> ADMIN_NOT_ACTIVE
        var notActiveResult = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.ModifyRole,
            _dummyBlob,
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            Set(_adminCipher, _pendingCipher),
            Set(_adminCipher, _memberCipher),
            Set(_pendingCipher));
        notActiveResult.IsFailure.Should().BeTrue();
        notActiveResult.Error.Code.Should().Be("ADMIN_NOT_ACTIVE");

        // Valid admin promotion -> succeeds
        var okResult = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.ModifyRole,
            _dummyBlob,
            _adminProof,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            Set(_adminCipher, _memberCipher),
            Set(_adminCipher, _memberCipher),
            Set(_pendingCipher));
        okResult.IsSuccess.Should().BeTrue();
        ledger.AdminUuidCiphertexts.Should().Contain(_memberCipher);
    }

    [Test]
    public void CommitMutation_ModifyMemberProfile_ActiveMemberSucceedsAndIgnoresRoleSets_PendingFails()
    {
        var ledger = CreateLedger();

        var pendingResult = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.ModifyMemberProfile,
            _dummyBlob,
            _pendingProof,
            _serverSecretParams,
            _verifier,
            _timeProvider);
        pendingResult.IsFailure.Should().BeTrue();
        pendingResult.Error.Code.Should().Be("UNAUTHORIZED_MUTATION");

        var activeResult = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.ModifyMemberProfile,
            _dummyBlob,
            _memberProof,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            Set(_memberCipher),
            Set(_memberCipher),
            Set());
        activeResult.IsSuccess.Should().BeTrue();
        ledger.AdminUuidCiphertexts.Should().BeEquivalentTo(Set(_adminCipher));
        ledger.ActiveUuidCiphertexts.Should().BeEquivalentTo(Set(_adminCipher, _memberCipher));
    }
}
