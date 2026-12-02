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
    private ZkPresentationBytes _dummyProof = null!;

    [SetUp]
    public void SetUp()
    {
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
        _verifier = new FakeZkGroupVerifier();
        _channelId = ChannelId.New();
        _relayIdentityId = PublicIdentityId.New();

        _dummyBlob = EncryptedEntriesBlob.FromSpan(new byte[] { 10, 20, 30 });
        _dummyParams = ZkGroupPublicParams.FromSpan(new byte[] { 1, 2, 3 });
        _dummyProof = ZkPresentationBytes.FromSpan(new byte[] { 99 });
    }

    private RelayGroupLedger CreateLedger()
    {
        return RelayGroupLedger.CreateGenesis(
            _channelId,
            _relayIdentityId,
            _dummyBlob,
            _dummyParams,
            _timeProvider).Value;
    }

    [Test]
    public void CreateGenesis_WithValidBlobAndParams_SucceedsAtEpochZero()
    {
        var result = RelayGroupLedger.CreateGenesis(
            _channelId,
            _relayIdentityId,
            _dummyBlob,
            _dummyParams,
            _timeProvider);

        result.IsSuccess.Should().BeTrue();
        var ledger = result.Value;
        ledger.CurrentEpoch.Value.Should().Be(0);
        ledger.EncryptedRosterBlob.Should().Be(_dummyBlob);
        ledger.PublicParams.Should().Be(_dummyParams);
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
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_CHANNEL_ID");
    }

    [Test]
    public void CommitMutation_WithMatchingBaseEpochAndValidProof_AdvancesEpochAndEmitsEvent()
    {
        var ledger = CreateLedger();
        ledger.ClearDomainEvents();

        var newBlob = EncryptedEntriesBlob.FromSpan(new byte[] { 40, 50 });

        var result = ledger.CommitMutation(
            baseEpoch: EpochNumber.Genesis,
            mutationKind: GroupLedgerMutationKind.AddPending,
            newRosterBlob: newBlob,
            presentation: _dummyProof,
            zkVerifier: _verifier,
            _timeProvider);

        result.IsSuccess.Should().BeTrue();
        ledger.CurrentEpoch.Value.Should().Be(1);
        ledger.EncryptedRosterBlob.Should().Be(newBlob);
        ledger.DomainEvents.Should().ContainSingle(e => e is EpochCommittedEvent);
    }

    [Test]
    public void CommitMutation_PassesMutationKindAndCurrentRosterToVerifier()
    {
        var ledger = CreateLedger();
        var newBlob = EncryptedEntriesBlob.FromSpan(new byte[] { 40, 50 });

        ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.PromotePending,
            newBlob,
            _dummyProof,
            _verifier,
            _timeProvider);

        _verifier.LastMutationKind.Should().Be(GroupLedgerMutationKind.PromotePending);
        _verifier.LastRosterBlob.Should().Be(_dummyBlob);
    }

    [Test]
    public void CommitMutation_WithMismatchedBaseEpoch_ReturnsEpochConflict()
    {
        var ledger = CreateLedger();

        var result = ledger.CommitMutation(
            baseEpoch: new EpochNumber(5),
            mutationKind: GroupLedgerMutationKind.DeleteMember,
            newRosterBlob: _dummyBlob,
            presentation: _dummyProof,
            zkVerifier: _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("EPOCH_CONFLICT");
        ledger.CurrentEpoch.Value.Should().Be(0);
    }

    [Test]
    public void CommitMutation_WithInvalidZkProof_ReturnsInvalidProofError()
    {
        var ledger = CreateLedger();
        _verifier.AlwaysValid = false;

        var result = ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.ModifyTitle,
            _dummyBlob,
            _dummyProof,
            _verifier,
            _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_ZK_PROOF");
        ledger.CurrentEpoch.Value.Should().Be(0);
    }

    [Test]
    public void CommitMutation_SupportsAllMutationKinds()
    {
        var ledger = CreateLedger();

        foreach (var kind in Enum.GetValues<GroupLedgerMutationKind>())
        {
            var result = ledger.CommitMutation(
                ledger.CurrentEpoch,
                kind,
                _dummyBlob,
                _dummyProof,
                _verifier,
                _timeProvider);

            result.IsSuccess.Should().BeTrue($"mutation kind {kind} should be committable");
        }

        ledger.CurrentEpoch.Value.Should().Be((uint)Enum.GetValues<GroupLedgerMutationKind>().Length);
    }

    [Test]
    public void VerifyDispatch_WithValidProofBoundToCiphertext_Succeeds()
    {
        var ledger = CreateLedger();

        byte[] ciphertext = { 1, 2, 3, 4 };
        var result = ledger.VerifyDispatch(_dummyProof, ciphertext, _verifier);

        result.IsSuccess.Should().BeTrue();
    }

    [Test]
    public void VerifyDispatch_WhenReplayedWithSameCiphertextAndProof_ReturnsReplayDetectedError()
    {
        var ledger = CreateLedger();

        byte[] ciphertext = { 1, 2, 3, 4 };
        ledger.VerifyDispatch(_dummyProof, ciphertext, _verifier).IsSuccess.Should().BeTrue();

        var replayResult = ledger.VerifyDispatch(_dummyProof, ciphertext, _verifier);
        replayResult.IsFailure.Should().BeTrue();
        replayResult.Error.Code.Should().Be("DISPATCH_REPLAY_DETECTED");
    }

    [Test]
    public void VerifyDispatch_WithEmptyCiphertext_ReturnsEmptyCiphertextError()
    {
        var ledger = CreateLedger();

        var result = ledger.VerifyDispatch(_dummyProof, ReadOnlySpan<byte>.Empty, _verifier);
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("EMPTY_CIPHERTEXT");
    }

    [Test]
    public void VerifyDispatch_AfterMutation_ReplayWindowIsReset()
    {
        var ledger = CreateLedger();
        byte[] ciphertext = { 1, 2, 3, 4 };
        ledger.VerifyDispatch(_dummyProof, ciphertext, _verifier).IsSuccess.Should().BeTrue();

        ledger.CommitMutation(
            EpochNumber.Genesis,
            GroupLedgerMutationKind.AddPending,
            _dummyBlob,
            _dummyProof,
            _verifier,
            _timeProvider).IsSuccess.Should().BeTrue();

        // Epoch changed, so the same ciphertext+proof is a fresh digest at the new epoch.
        var result = ledger.VerifyDispatch(_dummyProof, ciphertext, _verifier);
        result.IsSuccess.Should().BeTrue();
    }

    [Test]
    public void VerifyReadPresentation_WithValidProof_Succeeds()
    {
        var ledger = CreateLedger();

        var result = ledger.VerifyReadPresentation(_dummyProof, _verifier);

        result.IsSuccess.Should().BeTrue();
    }

    [Test]
    public void VerifyReadPresentation_WithInvalidProof_ReturnsInvalidProofError()
    {
        var ledger = CreateLedger();
        _verifier.AlwaysValid = false;

        var result = ledger.VerifyReadPresentation(_dummyProof, _verifier);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_ZK_PROOF");
    }
}
