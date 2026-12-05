using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Domain.IntegrationTests.Builders;
using Percolator.Domain.IntegrationTests.TestDoubles;

namespace Percolator.Domain.IntegrationTests;

[TestFixture]
public sealed class GroupMutationScenarioTests
{
    private ScenarioCryptoEngine _cryptoEngine = null!;
    private ScenarioZkProofEngine _zkEngine = null!;
    private InMemoryGroupCredentialsRepository _credentialsRepo = null!;
    private FixedTimeProvider _timeProvider = null!;

    private sealed class FixedTimeProvider : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 10, 3, 15, 0, 0, TimeSpan.Zero);
    }

    [SetUp]
    public void SetUp()
    {
        _cryptoEngine = new ScenarioCryptoEngine();
        _zkEngine = new ScenarioZkProofEngine();
        _credentialsRepo = new InMemoryGroupCredentialsRepository();
        _timeProvider = new FixedTimeProvider();
    }

    [Test]
    public async Task GroupRebase_ConcurrentEpochMutationConflict_ResolvesViaRebase()
    {
        // -------------------------------------------------------------------------
        // 1. SETUP: Alice and Bob are co-admins of "Strategy HQ"
        // -------------------------------------------------------------------------
        using var alice = ScenarioParticipant.Create("Alice", _cryptoEngine);
        using var bob = ScenarioParticipant.Create("Bob", _cryptoEngine);
        using var charlie = ScenarioParticipant.Create("Charlie", _cryptoEngine);

        var context = await ScenarioGroupBuilder
            .Create("Strategy HQ", alice, _cryptoEngine, _zkEngine, _timeProvider)
            .WithMember(bob)
            .BuildAsync(_credentialsRepo);

        using (context)
        {
            var channel = context.Channel;
            var ledger = context.Ledger;

            // Promote Bob to co-admin so Bob also has authorization to mutate
            channel.ChangeMemberRole(alice.IdentityId, bob.IdentityId, ChannelRole.Admin, _timeProvider).IsSuccess.Should().BeTrue();

            // Bob maintains a local replica of the GroupChannel, synchronized at the
            // genesis roster (Alice + Bob as active co-admins) at relay revision 0.
            var genesisActive = new MembershipState.Active(EpochNumber.Genesis, _timeProvider.UtcNow);
            var bobChannel = GroupChannel.Rehydrate(
                channel.Id,
                "Strategy HQ",
                EpochNumber.Genesis,
                _timeProvider.UtcNow,
                _timeProvider.UtcNow,
                new List<ChannelMember>
                {
                    new(alice.IdentityId, ChannelRole.Admin, genesisActive),
                    new(bob.IdentityId, ChannelRole.Admin, genesisActive)
                });

            // Both start synchronized at Genesis (Epoch 0)
            ledger.CurrentEpoch.Value.Should().Be(0);
            channel.CurrentEpoch.Value.Should().Be(3); // Genesis(0) -> InviteBob(1) -> PromoteBob(2) -> RoleAdmin(3)

            // Role-set helpers — the encrypted-UUID sets mirror the channel roster state
            // through the scenario's deterministic ciphertext mapping.
            HashSet<UuidCiphertextBytes> AdminSet() => new()
            {
                ScenarioZkProofEngine.CiphertextFor(alice.IdentityId),
                ScenarioZkProofEngine.CiphertextFor(bob.IdentityId)
            };
            HashSet<UuidCiphertextBytes> ActiveSet() => new()
            {
                ScenarioZkProofEngine.CiphertextFor(alice.IdentityId),
                ScenarioZkProofEngine.CiphertextFor(bob.IdentityId)
            };
            HashSet<UuidCiphertextBytes> PendingWithCharlie() => new()
            {
                ScenarioZkProofEngine.CiphertextFor(charlie.IdentityId)
            };

            // -------------------------------------------------------------------------
            // 2. CONCURRENT MUTATION ATTEMPT:
            //    Alice adds Charlie (Epoch 0 -> Epoch 1)
            //    Bob simultaneously renames the room to "War Room" (Epoch 0 -> Epoch 1)
            // -------------------------------------------------------------------------
            var aliceNewBlob = EncryptedEntriesBlob.FromSpan(new byte[160]);
            var aliceProof = _zkEngine.CreateScenarioPresentation(alice.IdentityId);

            // Alice submits to Relay Ledger -> Committed! CurrentEpoch becomes 1.
            // As an admin mutation she supplies the replacement role sets: Charlie enters
            // the pending set, and Bob's co-admin promotion is reflected in the admin set.
            var aliceCommit = ledger.CommitMutation(
                EpochNumber.Genesis,
                GroupLedgerMutationKind.AddPending,
                aliceNewBlob,
                aliceProof,
                ScenarioGroupBuilder.ScenarioServerSecretParams,
                _zkEngine,
                _timeProvider,
                AdminSet(),
                ActiveSet(),
                PendingWithCharlie());

            aliceCommit.IsSuccess.Should().BeTrue();
            ledger.CurrentEpoch.Value.Should().Be(1);

            // -------------------------------------------------------------------------
            // 3. BOB'S MUTATION ENCOUNTERS EPOCH_CONFLICT
            // -------------------------------------------------------------------------
            var bobNewBlob = EncryptedEntriesBlob.FromSpan(new byte[140]);
            var bobProof = _zkEngine.CreateScenarioPresentation(bob.IdentityId);

            // Bob submits against baseEpoch = 0, stale since Alice's commit.
            var bobCommit = ledger.CommitMutation(
                EpochNumber.Genesis,
                GroupLedgerMutationKind.ModifyTitle,
                bobNewBlob,
                bobProof,
                ScenarioGroupBuilder.ScenarioServerSecretParams,
                _zkEngine,
                _timeProvider,
                AdminSet(),
                ActiveSet(),
                PendingWithCharlie());

            bobCommit.IsFailure.Should().BeTrue();
            bobCommit.Error.Code.Should().Be("EPOCH_CONFLICT");
            bobCommit.Error.Description.Should().Contain("Rebase required");

            // -------------------------------------------------------------------------
            // 4. BOB RESOLVES CONFLICT VIA REBASE AND RETRIES AGAINST EPOCH 1
            // -------------------------------------------------------------------------
            // Bob fetches current members and current epoch (1) from relay ledger event
            var activeState = new MembershipState.Active(EpochNumber.Genesis, _timeProvider.UtcNow);
            var updatedMembers = new List<ChannelMember>
            {
                new(alice.IdentityId, ChannelRole.Admin, activeState),
                new(bob.IdentityId, ChannelRole.Admin, activeState),
                new(charlie.IdentityId, ChannelRole.Member, activeState)
            };

            bobChannel.Rebase(ledger.CurrentEpoch, updatedMembers, _timeProvider);
            bobChannel.CurrentEpoch.Value.Should().Be(1);
            bobChannel.Members.Should().HaveCount(3);

            // Bob reapplies his rename operation on top of Epoch 1
            bobChannel.RenameGroup(bob.IdentityId, "War Room", _timeProvider).IsSuccess.Should().BeTrue();
            bobChannel.Name.Should().Be("War Room");

            // Bob retries against Epoch 1. His presentation verifies to his ciphertext,
            // which is now in the ledger's admin set thanks to Alice's replacement sets.
            var finalBlob = EncryptedEntriesBlob.FromSpan(new byte[180]);
            var retryProof = _zkEngine.CreateScenarioPresentation(bob.IdentityId);

            var retryCommit = ledger.CommitMutation(
                ledger.CurrentEpoch,
                GroupLedgerMutationKind.ModifyTitle,
                finalBlob,
                retryProof,
                ScenarioGroupBuilder.ScenarioServerSecretParams,
                _zkEngine,
                _timeProvider,
                AdminSet(),
                ActiveSet(),
                PendingWithCharlie());

            retryCommit.IsSuccess.Should().BeTrue("Rebased mutation against Epoch 1 must succeed.");
            ledger.CurrentEpoch.Value.Should().Be(2);
        }
    }

    [Test]
    public async Task NonAdminMutation_IsRejectedByRoleSets()
    {
        using var alice = ScenarioParticipant.Create("Alice", _cryptoEngine);
        using var bob = ScenarioParticipant.Create("Bob", _cryptoEngine);

        var context = await ScenarioGroupBuilder
            .Create("Ops Room", alice, _cryptoEngine, _zkEngine, _timeProvider)
            .WithMember(bob)
            .BuildAsync(_credentialsRepo);

        using (context)
        {
            var ledger = context.Ledger;

            // Bob is a plain member — active but never admin. His presentation verifies,
            // yet the admin-only mutation must be rejected by the role-set check.
            var bobProof = _zkEngine.CreateScenarioPresentation(bob.IdentityId);
            var commit = ledger.CommitMutation(
                ledger.CurrentEpoch,
                GroupLedgerMutationKind.ModifyTitle,
                EncryptedEntriesBlob.FromSpan(new byte[140]),
                bobProof,
                ScenarioGroupBuilder.ScenarioServerSecretParams,
                _zkEngine,
                _timeProvider,
                new HashSet<UuidCiphertextBytes> { ScenarioZkProofEngine.CiphertextFor(alice.IdentityId) },
                new HashSet<UuidCiphertextBytes>
                {
                    ScenarioZkProofEngine.CiphertextFor(alice.IdentityId),
                    ScenarioZkProofEngine.CiphertextFor(bob.IdentityId)
                },
                new HashSet<UuidCiphertextBytes>());

            commit.IsFailure.Should().BeTrue();
            commit.Error.Code.Should().Be("UNAUTHORIZED_MUTATION");
            ledger.CurrentEpoch.Value.Should().Be(0, "a rejected mutation must not advance the epoch");
        }
    }

    [Test]
    public async Task InvalidPresentation_IsRejectedBeforeRoleChecks()
    {
        using var alice = ScenarioParticipant.Create("Alice", _cryptoEngine);

        var context = await ScenarioGroupBuilder
            .Create("Solo Room", alice, _cryptoEngine, _zkEngine, _timeProvider)
            .BuildAsync(_credentialsRepo);

        using (context)
        {
            var ledger = context.Ledger;
            _zkEngine.ShouldFailValidation = true;

            var proof = _zkEngine.CreateScenarioPresentation(alice.IdentityId);
            var commit = ledger.CommitMutation(
                ledger.CurrentEpoch,
                GroupLedgerMutationKind.ModifyTitle,
                EncryptedEntriesBlob.FromSpan(new byte[140]),
                proof,
                ScenarioGroupBuilder.ScenarioServerSecretParams,
                _zkEngine,
                _timeProvider,
                new HashSet<UuidCiphertextBytes> { ScenarioZkProofEngine.CiphertextFor(alice.IdentityId) },
                new HashSet<UuidCiphertextBytes> { ScenarioZkProofEngine.CiphertextFor(alice.IdentityId) },
                new HashSet<UuidCiphertextBytes>());

            commit.IsFailure.Should().BeTrue();
            commit.Error.Code.Should().Be("INVALID_ZK_PROOF");
        }
    }
}
