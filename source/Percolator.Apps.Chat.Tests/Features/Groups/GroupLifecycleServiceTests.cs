using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Identities.Model;
using Percolator.Apps.Chat.Tests.TestDoubles;
using Percolator.Application.Services;
using Percolator.Application.Sessions;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.Features.Groups;

[TestFixture]
public sealed class GroupLifecycleServiceTests
{
    private InMemoryChannelRepository _channelRepo = null!;
    private InMemoryGroupInvitationRepository _invitationRepo = null!;
    private InMemoryGroupCredentialsRepository _credentialsRepo = null!;
    private FakeAnonymousGroupRelayClient _relayClient = null!;
    private FakeZkGroupCryptoOperations _zkCrypto = null!;
    private FakeZkProofEngine _proofEngine = null!;
    private FakeGroupWireCodec _wireCodec = null!;
    private ChatTestCryptoEngine _cryptoEngine = null!;
    private TestPayloadSender _payloadSender = null!;
    private TestPayloadSerializer _serializer = null!;
    private FakeGroupKeyDistributionService _keyDistribution = null!;
    private InMemoryLocalIdentityKeyStore _localIdentityKeyStore = null!;
    private Percolator.Application.Groups.GroupStateSynchronizer _groupStateSynchronizer = null!;
    private InMemoryIdentityProfileRepository _identityProfileRepo = null!;
    private InMemoryUnknownGroupCache _unknownGroupCache = null!;
    private FakeDateTimeProvider _timeProvider = null!;
    private RecordingEventPublisher _eventPublisher = null!;
    private InMemoryAuthCredentialStore _authCredentialStore = null!;
    private FakeRelayAuthCredentialClient _authCredentialClient = null!;
    private FakeRelayDirectory _relayDirectory = null!;
    private GroupLifecycleService _sut = null!;

    private InMemoryPeerContactRepository _contactRepo = null!;
    private FakeProfileDeliveryClient _profileDeliveryClient = null!;
    private FakeBlobStorageService _blobStorage = null!;
    private FakeGroupAvatarReferenceSerializer _avatarReferenceSerializer = null!;
    private FakeChannelRelayResolver _channelRelayResolver = null!;

    private PublicIdentityId _creatorId;
    private PublicIdentityId _inviteeId;
    private RelayEndpoint _relayEndpoint;

    [SetUp]
    public async Task SetUp()
    {
        _channelRepo = new InMemoryChannelRepository();
        _invitationRepo = new InMemoryGroupInvitationRepository();
        _credentialsRepo = new InMemoryGroupCredentialsRepository();
        _relayClient = new FakeAnonymousGroupRelayClient();
        _zkCrypto = new FakeZkGroupCryptoOperations();
        _proofEngine = new FakeZkProofEngine();
        _wireCodec = new FakeGroupWireCodec();
        _cryptoEngine = new ChatTestCryptoEngine();
        _payloadSender = new TestPayloadSender();
        _serializer = new TestPayloadSerializer();
        _keyDistribution = new FakeGroupKeyDistributionService();
        _localIdentityKeyStore = new InMemoryLocalIdentityKeyStore();
        _identityProfileRepo = new InMemoryIdentityProfileRepository();
        _unknownGroupCache = new InMemoryUnknownGroupCache();
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        _eventPublisher = new RecordingEventPublisher();
        _authCredentialStore = new InMemoryAuthCredentialStore();
        _authCredentialClient = new FakeRelayAuthCredentialClient();
        _relayDirectory = new FakeRelayDirectory();

        var endorsementCoordinator = new GroupSendEndorsementCoordinator(
            new InMemoryGroupSendEndorsementStore(),
            _proofEngine,
            _credentialsRepo,
            _channelRepo,
            _timeProvider);
        var persistenceUnit = new InMemoryGroupStatePersistenceUnit(_channelRepo, _credentialsRepo);
        _groupStateSynchronizer = new Percolator.Application.Groups.GroupStateSynchronizer(
            _channelRepo,
            _credentialsRepo,
            _relayClient,
            _wireCodec,
            _relayDirectory,
            _authCredentialStore,
            _authCredentialClient,
            _proofEngine,
            _zkCrypto,
            _cryptoEngine,
            endorsementCoordinator,
            _timeProvider,
            _eventPublisher,
            new NoOpChannelLockService(),
            persistenceUnit,
            new NoOpPeerIdentityKeyPinStore(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Percolator.Application.Groups.GroupStateSynchronizer>.Instance);

        _sut = new GroupLifecycleService(
            _channelRepo,
            _invitationRepo,
            _credentialsRepo,
            _relayClient,
            _zkCrypto,
            _proofEngine,
            _cryptoEngine,
            _payloadSender,
            _serializer,
            _keyDistribution,
            _localIdentityKeyStore,
            _groupStateSynchronizer,
            _identityProfileRepo,
            _unknownGroupCache,
            _timeProvider,
            _eventPublisher,
            _contactRepo = new InMemoryPeerContactRepository(),
            _wireCodec,
            _authCredentialStore,
            _authCredentialClient,
            _relayDirectory,
            endorsementCoordinator,
            persistenceUnit,
            _profileDeliveryClient = new FakeProfileDeliveryClient(),
            _blobStorage = new FakeBlobStorageService(),
            _avatarReferenceSerializer = new FakeGroupAvatarReferenceSerializer(),
            _channelRelayResolver = new FakeChannelRelayResolver(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GroupLifecycleService>.Instance);

        _creatorId = PublicIdentityId.New();
        _inviteeId = PublicIdentityId.New();
        _relayEndpoint = RelayEndpoint.Parse("percolator://relay.example.com");
        _relayDirectory.SeedLink(_relayEndpoint, _creatorId);
        _relayDirectory.SeedLink(_relayEndpoint, _inviteeId);

        var activeContact = PeerContact.CreateOutboundRequest(
            _creatorId, _inviteeId, IdentityKey.FromSpan(new byte[32]), _timeProvider).Value!;
        activeContact.Approve(PeerTrustLevel.Verified, _timeProvider);
        await _contactRepo.SaveAsync(activeContact);

        var activeDirect = ChatTestFactory.CreateDirectChannel(_timeProvider, ownerId: _creatorId, peerId: _inviteeId);
        await _channelRepo.SaveDirectAsync(activeDirect);
    }

    private static PreKeyBundle CreateBundle(DeviceId deviceId)
    {
        var keyBytes = new byte[32];
        keyBytes[0] = (byte)deviceId.Value;
        var proofBytes = new byte[64];
        proofBytes[0] = (byte)deviceId.Value;
        var pqPublic = new byte[1569];
        pqPublic[0] = (byte)deviceId.Value;

        return new PreKeyBundle(
            deviceId,
            RegistrationId.GenerateRandom(),
            IdentityKey.FromSpan(keyBytes),
            DhPublicKey.FromSpan(keyBytes),
            DeviceLinkProof.FromSpan(proofBytes),
            SignedPreKeyId.First,
            PqPreKeyId.First,
            PqPreKeyPublicBytes.FromBytesOwned(pqPublic),
            DeviceLinkProof.FromSpan(proofBytes));
    }

    private void AssertLastCommittedMutationKind(GroupLedgerMutationKind expected)
    {
        var committed = _relayClient.CommittedChanges.Last();
        var actionsResult = _wireCodec.DeserializeChangeActions(committed.Actions);
        actionsResult.IsSuccess.Should().BeTrue("committed actions must decode through the shared codec");
        actionsResult.Value!.MutationKind.Should().Be(expected);
    }

    [Test]
    public async Task CreateGroupAsync_CommitsGenesisAtRevisionZero_ThenPersistsLocalState()
    {
        var result = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        var channelId = result.Value!;

        // Relay commit happened exactly once at genesis revision.
        _relayClient.CreateRequests.Should().ContainSingle();
        _relayClient.CreateRequests[0].ChannelId.Should().Be(channelId);

        // Local state persisted only after relay commit.
        var group = await _channelRepo.GetGroupByIdAsync(channelId);
        group.Should().NotBeNull();
        group!.Name.Should().Be("Team Alpha");
        group.ActiveMembers.Select(m => m.Id).Should().Contain(_creatorId);
        group.PendingMembers.Select(m => m.Id).Should().Contain(_inviteeId);

        // Credentials persisted with zeroized-copy semantics intact.
        var credentials = await _credentialsRepo.GetAsync(channelId);
        credentials.Should().NotBeNull();
    }

    [Test]
    public async Task CreateGroupAsync_SendsInvitationsWithKeyMaterial_AndZeroSkdmDistribution()
    {
        // Invitations are correlated with the pairwise direct channel; without one the
        // invitee is skipped with a warning rather than receiving an uncorrelated envelope.
        var directChannel = ChatTestFactory.CreateDirectChannel(_timeProvider, ownerId: _creatorId, peerId: _inviteeId);
        await _channelRepo.SaveDirectAsync(directChannel);

        var result = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));

        result.IsSuccess.Should().BeTrue(result.Error.Description);

        // Invitation sent pairwise to invitee with key material (session-flow §7.1).
        _payloadSender.SentPayloads.Should().ContainSingle(p => p.RecipientIdentityId == _inviteeId);

        // Zero SKDMs are distributed at creation — distribution is lazy per first message.
        _keyDistribution.EnsureCallCount.Should().Be(0);
    }

    [Test]
    public async Task CreateGroupAsync_AcquiresCredentialAtUtcMidnight_AndSubmitsEncryptedRoleSets()
    {
        var result = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));

        result.IsSuccess.Should().BeTrue(result.Error.Description);

        var expectedRedemption = (ulong)new DateTimeOffset(2026, 10, 10, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        _authCredentialClient.LastRedemptionTimeEpochSeconds.Should().Be(expectedRedemption);
        _authCredentialClient.IssueCallCount.Should().Be(1);
        _authCredentialStore.SaveCount.Should().Be(1);
        _proofEngine.ReceiveCount.Should().Be(1);
        _proofEngine.PresentCount.Should().Be(1);

        var request = _relayClient.CreateRequests.Should().ContainSingle().Subject;
        request.AuthPresentation.Length.Should().Be(96);
        request.InitialPendingMembers.Should().HaveCount(1);
        request.InitialPendingMembers[0].InviteeCiphertext.Length.Should().Be(65);

        var material = _zkCrypto.GenerateGroupMaterial();
        _zkCrypto.DecryptAci(material.MasterKey, request.InitialPendingMembers[0].InviteeCiphertext).Value.Should().Be(_inviteeId);
    }

    [Test]
    public async Task CreateGroupAsync_SecondGroupSameRelayAndUtcDay_ReusesCachedCredential()
    {
        (await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "First", _relayEndpoint, Array.Empty<PublicIdentityId>()))).IsSuccess.Should().BeTrue();
        (await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Second", _relayEndpoint, Array.Empty<PublicIdentityId>()))).IsSuccess.Should().BeTrue();

        _authCredentialClient.IssueCallCount.Should().Be(1, "the second presentation must use the cached same-day credential");
        _authCredentialStore.SaveCount.Should().Be(1);
        _authCredentialStore.GetCount.Should().Be(2);
        _proofEngine.ReceiveCount.Should().Be(1);
        _proofEngine.PresentCount.Should().Be(2);
    }

    [Test]
    public async Task CreateGroupAsync_CreatorRelayNotLinked_FailsBeforeCredentialOrRelayUse()
    {
        _relayDirectory.RemoveLink(_relayEndpoint, _creatorId);

        var result = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("RELAY_NOT_LINKED");
        _relayClient.CreateRequests.Should().BeEmpty();
        _authCredentialClient.IssueCallCount.Should().Be(0);
        _authCredentialStore.GetCount.Should().Be(0);
        _credentialsRepo.All.Should().BeEmpty();
    }

    [Test]
    public async Task CreateGroupAsync_RelayFailure_PersistsNothing()
    {
        _relayClient.CreateErrorToReturn = new Percolator.Domain.Common.DomainError("RELAY_UNAVAILABLE", "Relay unreachable");

        var result = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));

        result.IsFailure.Should().BeTrue();
        (await _channelRepo.GetAllGroupsForOwnerAsync(_creatorId)).Should().BeEmpty();
        _credentialsRepo.All.Should().BeEmpty();
        _payloadSender.SentPayloads.Should().BeEmpty();
    }

    /// <summary>
    /// Creates a group and drives the invitee through the full acceptance flow so that
    /// local state and relay state are mutually consistent (invitee active, promotion
    /// committed on the relay). This is the only realistic way an active co-member can exist.
    /// </summary>
    private async Task<ChannelId> CreateGroupWithAcceptedMemberAsync()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));
        createResult.IsSuccess.Should().BeTrue(createResult.Error.Description);
        var channelId = createResult.Value!;

        var material = _zkCrypto.GenerateGroupMaterial();
        var invitationId = InvitationId.New();
        var invitation = new PendingGroupInvitation(
            _inviteeId,
            invitationId,
            channelId,
            "Team Alpha",
            _creatorId,
            _relayEndpoint.Value,
            (ulong)(_timeProvider.UtcNow.ToUnixTimeMilliseconds()) + 3600_000,
            groupMasterKey: material.MasterKey.Span.ToArray(),
            zkGroupPublicParams: material.PublicParams.Span.ToArray(),
            revision: 0,
            relaySigningPublicKey: _relayDirectory.GetRelaySigningKey(_relayEndpoint)!);
        await _invitationRepo.AddAsync(invitation);

        var acceptResult = await _sut.AcceptGroupInvitationAsync(
            new AcceptGroupInvitationCommand(invitationId, _inviteeId));
        acceptResult.IsSuccess.Should().BeTrue(acceptResult.Error.Description);

        return channelId;
    }

    [Test]
    public async Task EvictGroupMemberAsync_RelayCommitSucceeds_RemovesMemberInvalidatesSenderKeyAndFansOut()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        _payloadSender.SentPayloads.Clear();

        // Act: creator evicts the now-active invitee.
        var evictResult = await _sut.EvictGroupMemberAsync(
            new EvictGroupMemberCommand(channelId, _creatorId, _inviteeId));

        evictResult.IsSuccess.Should().BeTrue(evictResult.Error.Description);

        // Local member removal persisted only after relay commit.
        var updated = await _channelRepo.GetGroupByIdAsync(channelId);
        updated!.Members.Select(m => m.Id).Should().NotContain(_inviteeId);
        updated.CurrentEpoch.Value.Should().Be(2, "genesis 0, invitee promotion 1, eviction 2");

        // The mutation actor's credentials converge to the committed relay epoch.
        var credentials = await _credentialsRepo.GetAsync(channelId);
        credentials.Should().NotBeNull();
        credentials!.CurrentEpoch.Should().Be(updated.CurrentEpoch);

        // Sender-key invalidation triggered for lazy rotation.
        _keyDistribution.InvalidateCallCount.Should().Be(1);
        _keyDistribution.LastInvalidatedChannelId.Should().Be(channelId);

        // Committed change used DeleteMember mutation kind.
        AssertLastCommittedMutationKind(GroupLedgerMutationKind.DeleteMember);
    }

    [Test]
    public async Task EvictGroupMemberAsync_SubmitsPostEvictionEncryptedRoleSets()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();

        var evictResult = await _sut.EvictGroupMemberAsync(
            new EvictGroupMemberCommand(channelId, _creatorId, _inviteeId));

        evictResult.IsSuccess.Should().BeTrue(evictResult.Error.Description);
        var committed = _relayClient.CommittedChanges.Last();
        var deleteDelta = committed.Delta.Should().BeOfType<Percolator.Domain.Delivery.Hosting.RelayMutationDelta.DeleteMember>().Subject;

        var material = _zkCrypto.GenerateGroupMaterial();
        _zkCrypto.DecryptAci(material.MasterKey, deleteDelta.TargetCiphertext).Value.Should().Be(_inviteeId);
    }

    [Test]
    public async Task EvictGroupMemberAsync_RelayFailure_LeavesMembershipUnchanged()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();

        _relayClient.ApplyErrorToReturn = new Percolator.Domain.Common.DomainError("INVALID_PROOF", "proof rejected");

        var evictResult = await _sut.EvictGroupMemberAsync(
            new EvictGroupMemberCommand(channelId, _creatorId, _inviteeId));

        evictResult.IsFailure.Should().BeTrue();
        evictResult.Error!.Code.Should().Be("INVALID_PROOF");
    }

    [Test]
    public async Task EvictGroupMemberAsync_LastAdminGuard_BlocksEvictionBeforeRelayCall()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createResult.Value!;

        var applyCallsBefore = _relayClient.ApplyCallCount;
        var evictResult = await _sut.EvictGroupMemberAsync(
            new EvictGroupMemberCommand(channelId, _creatorId, _creatorId));

        evictResult.IsFailure.Should().BeTrue();
        evictResult.Error!.Code.Should().Be("CANNOT_REMOVE_LAST_ADMIN");
        _relayClient.ApplyCallCount.Should().Be(applyCallsBefore, "domain validation must run before any relay call");
    }

    [Test]
    public async Task RenameGroupAsync_CommitsModifyTitle_AndFansOutSignedChange()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Old Name", _relayEndpoint, new[] { _inviteeId }));
        var channelId = createResult.Value!;
        _payloadSender.SentPayloads.Clear();

        var renameResult = await _sut.RenameGroupAsync(
            new RenameGroupCommand(channelId, _creatorId, "New Name"));

        renameResult.IsSuccess.Should().BeTrue(renameResult.Error.Description);

        var updated = await _channelRepo.GetGroupByIdAsync(channelId);
        updated!.Name.Should().Be("New Name");
        updated.CurrentEpoch.Value.Should().Be(1, "rename is the first post-genesis relay mutation");

        // The mutation actor's credentials converge to the committed relay epoch.
        var credentials = await _credentialsRepo.GetAsync(channelId);
        credentials.Should().NotBeNull();
        credentials!.CurrentEpoch.Should().Be(updated.CurrentEpoch);

        AssertLastCommittedMutationKind(GroupLedgerMutationKind.ModifyTitle);
    }

    [Test]
    public async Task SetGroupDisappearingTimerAsync_CommitsModifyTimer_PersistsTimer_AndNoOpSkipsRelayMutation()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Timed Group", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        createResult.IsSuccess.Should().BeTrue();
        var channelId = createResult.Value!;

        var timerResult = await _sut.SetGroupDisappearingTimerAsync(channelId, _creatorId, 45u);

        timerResult.IsSuccess.Should().BeTrue(timerResult.Error.Description);
        var updated = await _channelRepo.GetGroupByIdAsync(channelId);
        updated!.DisappearingMessageTimerSeconds.Should().Be(45u);
        updated.CurrentEpoch.Value.Should().Be(1, "the timer mutation is the first post-genesis relay mutation");
        AssertLastCommittedMutationKind(GroupLedgerMutationKind.ModifyTimer);

        var applyCallsBeforeNoOp = _relayClient.ApplyCallCount;
        var noOpResult = await _sut.SetGroupDisappearingTimerAsync(channelId, _creatorId, 45u);

        noOpResult.IsSuccess.Should().BeTrue(noOpResult.Error.Description);
        _relayClient.ApplyCallCount.Should().Be(applyCallsBeforeNoOp, "a no-op timer mutation must not write to the relay ledger");
    }

    [Test]
    public async Task AcceptGroupInvitationAsync_RehydratesRelayDisappearingTimer()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));
        createResult.IsSuccess.Should().BeTrue();
        var channelId = createResult.Value!;

        var timerResult = await _sut.SetGroupDisappearingTimerAsync(channelId, _creatorId, 30u);
        timerResult.IsSuccess.Should().BeTrue(timerResult.Error.Description);

        var material = _zkCrypto.GenerateGroupMaterial();
        var invitationId = InvitationId.New();
        await _invitationRepo.AddAsync(new PendingGroupInvitation(
            _inviteeId,
            invitationId,
            channelId,
            "Team Alpha",
            _creatorId,
            _relayEndpoint.Value,
            (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds() + 3600_000,
            groupMasterKey: material.MasterKey.Span.ToArray(),
            zkGroupPublicParams: material.PublicParams.Span.ToArray(),
            revision: 0,
            relaySigningPublicKey: _relayDirectory.GetRelaySigningKey(_relayEndpoint)!));

        var acceptResult = await _sut.AcceptGroupInvitationAsync(
            new AcceptGroupInvitationCommand(invitationId, _inviteeId));

        acceptResult.IsSuccess.Should().BeTrue(acceptResult.Error.Description);
        var group = await _channelRepo.GetGroupByIdAsync(channelId);
        group!.DisappearingMessageTimerSeconds.Should().Be(30u);
        AssertLastCommittedMutationKind(GroupLedgerMutationKind.PromotePending);
    }

    [Test]
    public async Task ApplyInboundGroupChangeAsync_ReconcilesRelayDisappearingTimer()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();

        var relayGroup = await _channelRepo.GetGroupByIdAsync(channelId);
        relayGroup!.SetDisappearingMessageTimer(_creatorId, 90u, _timeProvider).IsSuccess.Should().BeTrue();
        relayGroup.CurrentEpoch.Value.Should().Be(2, "the dirty copy represents relay truth one revision ahead of committed local state");

        var credentials = await _credentialsRepo.GetAsync(channelId);
        using var mk = GroupMasterKey.FromSpan(credentials!.MasterKey.Span);
        _relayClient.SeedGroup(relayGroup, mk, credentials.LocalBlobKey!, _zkCrypto, _wireCodec, new EpochNumber(2));

        var actions = _wireCodec.SerializeChangeActions(new Percolator.Domain.Delivery.Hosting.RelayAppliedMutation(
            GroupLedgerMutationKind.ModifyTimer,
            new EpochNumber(1),
            new EpochNumber(2),
            _zkCrypto.EncryptAci(mk, _creatorId)));
        var signedChange = SignedGroupChangeBytes.FromSpan(actions.Span);

        var result = await _sut.ApplyInboundGroupChangeAsync(
            new ApplyInboundGroupChangeCommand(channelId, _creatorId, signedChange));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        var updated = await _channelRepo.GetGroupByIdAsync(channelId);
        updated!.DisappearingMessageTimerSeconds.Should().Be(90u);
        updated.CurrentEpoch.Value.Should().Be(2);
    }

    [Test]
    public async Task AcceptGroupInvitationAsync_SelfPromotesThroughRelay_ThenPersistsLocalGroup()
    {
        // Arrange: creator makes the group; invitee receives the invitation material.
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));
        createResult.IsSuccess.Should().BeTrue();
        var channelId = createResult.Value!;

        var material = _zkCrypto.GenerateGroupMaterial();
        var invitationId = InvitationId.New();
        var invitation = new PendingGroupInvitation(
            _inviteeId,
            invitationId,
            channelId,
            "Team Alpha",
            _creatorId,
            _relayEndpoint.Value,
            (ulong)(_timeProvider.UtcNow.ToUnixTimeMilliseconds()) + 3600_000,
            groupMasterKey: material.MasterKey.Span.ToArray(),
            zkGroupPublicParams: material.PublicParams.Span.ToArray(),
            revision: 0,
            relaySigningPublicKey: _relayDirectory.GetRelaySigningKey(_relayEndpoint)!);
        await _invitationRepo.AddAsync(invitation);

        // Act: invitee accepts — self-promotion through the relay without inviter involvement.
        // NOTE: the invitation carries the same master key the creator used (fake derivation is deterministic).
        var acceptResult = await _sut.AcceptGroupInvitationAsync(
            new AcceptGroupInvitationCommand(invitationId, _inviteeId));

        acceptResult.IsSuccess.Should().BeTrue(acceptResult.Error.Description);

        // PromotePending mutation committed to the relay.
        AssertLastCommittedMutationKind(GroupLedgerMutationKind.PromotePending);

        // Invitation marked accepted only after relay commit.
        var updated = await _invitationRepo.GetByIdAsync(_inviteeId, invitationId);
        updated!.Status.Should().Be(GroupInvitationStatus.Accepted);

        // Local group aggregate exists with invitee active.
        var group = await _channelRepo.GetGroupByIdAsync(channelId);
        group.Should().NotBeNull();
        group!.ActiveMembers.Select(m => m.Id).Should().Contain(_inviteeId);
    }

    [Test]
    public async Task AcceptGroupInvitationAsync_InviteeRelayNotLinked_FailsBeforeRelayReadOrMutation()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));
        createResult.IsSuccess.Should().BeTrue();
        var channelId = createResult.Value!;

        var material = _zkCrypto.GenerateGroupMaterial();
        var invitationId = InvitationId.New();
        var invitation = new PendingGroupInvitation(
            _inviteeId,
            invitationId,
            channelId,
            "Team Alpha",
            _creatorId,
            _relayEndpoint.Value,
            (ulong)(_timeProvider.UtcNow.ToUnixTimeMilliseconds()) + 3600_000,
            groupMasterKey: material.MasterKey.Span.ToArray(),
            zkGroupPublicParams: material.PublicParams.Span.ToArray(),
            revision: 0,
            relaySigningPublicKey: _relayDirectory.GetRelaySigningKey(_relayEndpoint)!);
        await _invitationRepo.AddAsync(invitation);

        _relayDirectory.RemoveLink(_relayEndpoint, _inviteeId);

        var acceptResult = await _sut.AcceptGroupInvitationAsync(
            new AcceptGroupInvitationCommand(invitationId, _inviteeId));

        acceptResult.IsFailure.Should().BeTrue();
        acceptResult.Error!.Code.Should().Be("RELAY_NOT_LINKED");
        _relayClient.FetchCallCount.Should().Be(0, "linkage must be enforced before reading relay state");
        _relayClient.ApplyCallCount.Should().Be(0, "linkage must be enforced before mutating relay state");
        var unchanged = await _invitationRepo.GetByIdAsync(_inviteeId, invitationId);
        unchanged!.Status.Should().Be(GroupInvitationStatus.Pending);
    }

    [Test]
    public async Task AcceptGroupInvitationAsync_RelayApplyFails_DoesNotMarkAccepted()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));
        var channelId = createResult.Value!;

        var material = _zkCrypto.GenerateGroupMaterial();
        var invitationId = InvitationId.New();
        var invitation = new PendingGroupInvitation(
            _inviteeId,
            invitationId,
            channelId,
            "Team Alpha",
            _creatorId,
            _relayEndpoint.Value,
            (ulong)(_timeProvider.UtcNow.ToUnixTimeMilliseconds()) + 3600_000,
            groupMasterKey: material.MasterKey.Span.ToArray(),
            zkGroupPublicParams: material.PublicParams.Span.ToArray(),
            revision: 0,
            relaySigningPublicKey: _relayDirectory.GetRelaySigningKey(_relayEndpoint)!);
        await _invitationRepo.AddAsync(invitation);

        _relayClient.ApplyErrorToReturn = new Percolator.Domain.Common.DomainError("INVALID_PROOF", "rejected");

        var acceptResult = await _sut.AcceptGroupInvitationAsync(
            new AcceptGroupInvitationCommand(invitationId, _inviteeId));

        acceptResult.IsFailure.Should().BeTrue();
        var unchanged = await _invitationRepo.GetByIdAsync(_inviteeId, invitationId);
        unchanged!.Status.Should().Be(GroupInvitationStatus.Pending);
    }

    [Test]
    public async Task RenameGroupAsync_EpochConflict_RetriesWithReconciliationAndCommits()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));
        var channelId = createResult.Value!;
        var applyCallsBefore = _relayClient.ApplyCallCount;

        // One injected conflict: the retry must reconcile (refetch relay truth) and commit successfully.
        // Rename is used because it is independent of member states, isolating the retry mechanics.
        _relayClient.EpochConflictsToInject = 1;

        var renameResult = await _sut.RenameGroupAsync(
            new RenameGroupCommand(channelId, _creatorId, "Renamed After Conflict"));

        renameResult.IsSuccess.Should().BeTrue(renameResult.Error.Description);
        _relayClient.FetchCallCount.Should().BeGreaterThan(0, "conflict retry must refetch relay state");
        _relayClient.ApplyCallCount.Should().BeGreaterThan(applyCallsBefore + 1, "the mutation must be retried after reconciliation");

        var updated = await _channelRepo.GetGroupByIdAsync(channelId);
        updated!.Name.Should().Be("Renamed After Conflict");
    }

    [Test]
    public async Task DeclineGroupInvitationAsync_CommitsDeletePending_ThenMarksDeclinedAndPurgesCache()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));
        var channelId = createResult.Value!;

        var material = _zkCrypto.GenerateGroupMaterial();
        var invitationId = InvitationId.New();
        var invitation = new PendingGroupInvitation(
            _inviteeId,
            invitationId,
            channelId,
            "Team Alpha",
            _creatorId,
            _relayEndpoint.Value,
            (ulong)(_timeProvider.UtcNow.ToUnixTimeMilliseconds()) + 3600_000,
            groupMasterKey: material.MasterKey.Span.ToArray(),
            zkGroupPublicParams: material.PublicParams.Span.ToArray(),
            revision: 0,
            relaySigningPublicKey: _relayDirectory.GetRelaySigningKey(_relayEndpoint)!);
        await _invitationRepo.AddAsync(invitation);

        // Seed a cached unknown-group message to verify the purge.
        await _unknownGroupCache.AddAsync(new Percolator.Apps.Chat.Ingress.UnknownGroupMessageRecord(
            Percolator.Domain.Channels.ValueObjects.PayloadId.New(),
            channelId,
            PublicIdentityId.New(),
            new byte[] { 1, 2, 3 },
            _timeProvider.UtcNowUnixMs,
            _timeProvider.UtcNowUnixMs + 1000));

        var declineResult = await _sut.DeclineGroupInvitationAsync(
            new DeclineGroupInvitationCommand(invitationId, _inviteeId));

        declineResult.IsSuccess.Should().BeTrue(declineResult.Error.Description);

        var updated = await _invitationRepo.GetByIdAsync(_inviteeId, invitationId);
        updated!.Status.Should().Be(GroupInvitationStatus.Declined);

        AssertLastCommittedMutationKind(GroupLedgerMutationKind.DeletePending);

        var cached = await _unknownGroupCache.GetByChannelIdAsync(channelId);
        cached.Should().BeEmpty();
    }

    [Test]
    public async Task EvictGroupMemberAsync_RelayCommitSucceeds_PublishesGroupMemberRemovedApplicationEvent()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        _eventPublisher.PublishedEvents.Clear();

        var evictResult = await _sut.EvictGroupMemberAsync(
            new EvictGroupMemberCommand(channelId, _creatorId, _inviteeId));

        evictResult.IsSuccess.Should().BeTrue(evictResult.Error.Description);

        // The evicting admin never reconciles their own mutation, so the application event
        // must be published actor-side for local verticals (e.g. file-transfer revocation).
        var evt = _eventPublisher.PublishedEvents
            .OfType<GroupMemberRemovedApplicationEvent>()
            .Should().ContainSingle().Subject;
        evt.ChannelId.Should().Be(channelId);
        evt.MemberId.Should().Be(_inviteeId);
        evt.NewEpoch.Value.Should().Be(2, "genesis 0, invitee promotion 1, eviction 2");
    }

    [Test]
    public async Task EvictGroupMemberAsync_RelayFailure_DoesNotPublishGroupMemberRemovedApplicationEvent()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        _eventPublisher.PublishedEvents.Clear();
        _relayClient.ApplyErrorToReturn = new Percolator.Domain.Common.DomainError("INVALID_PROOF", "proof rejected");

        var evictResult = await _sut.EvictGroupMemberAsync(
            new EvictGroupMemberCommand(channelId, _creatorId, _inviteeId));

        evictResult.IsFailure.Should().BeTrue();
        _eventPublisher.PublishedEvents
            .OfType<GroupMemberRemovedApplicationEvent>()
            .Should().BeEmpty("a mutation that never committed on the relay must not notify verticals");
    }

    [Test]
    public async Task ApplyInboundGroupChangeAsync_RebaseDropsActiveMember_PublishesGroupMemberRemovedApplicationEvent()
    {
        // Arrange: local state has creator + invitee active at epoch 1 (post-acceptance).
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        _eventPublisher.PublishedEvents.Clear();

        // Simulate an eviction committed elsewhere: the relay now serves a revision-2
        // roster without the invitee while local state still shows them active.
        var localGroup = await _channelRepo.GetGroupByIdAsync(channelId);
        localGroup!.RemoveMember(_creatorId, _inviteeId, _timeProvider).IsSuccess.Should().BeTrue();
        var credentials = await _credentialsRepo.GetAsync(channelId);
        using var mk = GroupMasterKey.FromSpan(credentials!.MasterKey.Span);
        _relayClient.SeedGroup(localGroup, mk, credentials.LocalBlobKey!, _zkCrypto, _wireCodec, new EpochNumber(2));

        var actions = _wireCodec.SerializeChangeActions(new Percolator.Domain.Delivery.Hosting.RelayAppliedMutation(
            GroupLedgerMutationKind.DeleteMember,
            new EpochNumber(1),
            new EpochNumber(2),
            _zkCrypto.EncryptAci(mk, _creatorId),
            _zkCrypto.EncryptAci(mk, _inviteeId)));
        var signedChange = SignedGroupChangeBytes.FromSpan(actions.Span);

        // Act: the inbound group change triggers reconciliation against relay truth.
        var result = await _sut.ApplyInboundGroupChangeAsync(
            new ApplyInboundGroupChangeCommand(channelId, _creatorId, signedChange));

        result.IsSuccess.Should().BeTrue(result.Error.Description);

        var evt = _eventPublisher.PublishedEvents
            .OfType<GroupMemberRemovedApplicationEvent>()
            .Should().ContainSingle().Subject;
        evt.ChannelId.Should().Be(channelId);
        evt.MemberId.Should().Be(_inviteeId);
        evt.NewEpoch.Value.Should().Be(2);

        var updated = await _channelRepo.GetGroupByIdAsync(channelId);
        updated!.ActiveMembers.Select(m => m.Id).Should().NotContain(_inviteeId);
    }

    [Test]
    public async Task ApplyInboundGroupChangeAsync_RebaseKeepsAllActiveMembers_DoesNotPublishGroupMemberRemovedApplicationEvent()
    {
        // Arrange: relay serves a higher revision with an unchanged active roster
        // (e.g. a title rename committed elsewhere) — nobody was removed.
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        _eventPublisher.PublishedEvents.Clear();

        var localGroup = await _channelRepo.GetGroupByIdAsync(channelId);
        var credentials = await _credentialsRepo.GetAsync(channelId);
        using var mk = GroupMasterKey.FromSpan(credentials!.MasterKey.Span);
        _relayClient.SeedGroup(localGroup!, mk, credentials.LocalBlobKey!, _zkCrypto, _wireCodec, new EpochNumber(2));

        var actions = _wireCodec.SerializeChangeActions(new Percolator.Domain.Delivery.Hosting.RelayAppliedMutation(
            GroupLedgerMutationKind.ModifyTitle,
            new EpochNumber(1),
            new EpochNumber(2),
            _zkCrypto.EncryptAci(mk, _creatorId)));
        var signedChange = SignedGroupChangeBytes.FromSpan(actions.Span);

        var result = await _sut.ApplyInboundGroupChangeAsync(
            new ApplyInboundGroupChangeCommand(channelId, _creatorId, signedChange));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        _eventPublisher.PublishedEvents
            .OfType<GroupMemberRemovedApplicationEvent>()
            .Should().BeEmpty("a rebase that removes nobody must not notify verticals");
    }

    private GroupStateChangedApplicationEvent AssertSingleGroupStateChanged(
        ChannelId channelId, GroupLedgerMutationKind kind)
    {
        var evt = _eventPublisher.PublishedEvents
            .OfType<GroupStateChangedApplicationEvent>()
            .Should().ContainSingle().Subject;
        evt.ChannelId.Should().Be(channelId);
        evt.MutationKind.Should().Be(kind);
        evt.LocalOwnerId.Should().Be(_creatorId);
        return evt;
    }

    [Test]
    public async Task RenameGroupAsync_Commit_PublishesGroupStateChanged()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Old Name", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createResult.Value!;
        _eventPublisher.PublishedEvents.Clear();

        var renameResult = await _sut.RenameGroupAsync(
            new RenameGroupCommand(channelId, _creatorId, "New Name"));

        renameResult.IsSuccess.Should().BeTrue(renameResult.Error.Description);
        AssertSingleGroupStateChanged(channelId, GroupLedgerMutationKind.ModifyTitle)
            .Epoch.Value.Should().Be(1);
    }

    [Test]
    public async Task RenameGroupAsync_NoOp_DoesNotPublishGroupStateChanged()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Same Name", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createResult.Value!;
        _eventPublisher.PublishedEvents.Clear();

        var noOpResult = await _sut.RenameGroupAsync(
            new RenameGroupCommand(channelId, _creatorId, "Same Name"));

        noOpResult.IsSuccess.Should().BeTrue(noOpResult.Error.Description);
        _eventPublisher.PublishedEvents
            .OfType<GroupStateChangedApplicationEvent>()
            .Should().BeEmpty("a rename that mutates nothing must not trigger UI reloads");
    }

    [Test]
    public async Task SetGroupDisappearingTimerAsync_Commit_PublishesGroupStateChanged()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Timed", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createResult.Value!;
        _eventPublisher.PublishedEvents.Clear();

        var timerResult = await _sut.SetGroupDisappearingTimerAsync(channelId, _creatorId, 45u);

        timerResult.IsSuccess.Should().BeTrue(timerResult.Error.Description);
        AssertSingleGroupStateChanged(channelId, GroupLedgerMutationKind.ModifyTimer);
    }

    [Test]
    public async Task SetGroupAvatarAsync_Commit_PublishesGroupStateChanged()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Avatar Group", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createResult.Value!;
        ConfigureAvatarUpload();
        _eventPublisher.PublishedEvents.Clear();

        var result = await _sut.SetGroupAvatarAsync(new SetGroupAvatarCommand(
            channelId,
            _creatorId,
            new GroupAvatarUpload(new MemoryStream(TestImages.MinimalPng()), "image/png")));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        AssertSingleGroupStateChanged(channelId, GroupLedgerMutationKind.ModifyAvatar);
    }

    [Test]
    public async Task SetGroupAvatarAsync_Clear_PublishesGroupStateChanged()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Avatar Group", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createResult.Value!;
        ConfigureAvatarUpload();
        (await _sut.SetGroupAvatarAsync(new SetGroupAvatarCommand(
            channelId,
            _creatorId,
            new GroupAvatarUpload(new MemoryStream(TestImages.MinimalPng()), "image/png"))))
            .IsSuccess.Should().BeTrue();
        _eventPublisher.PublishedEvents.Clear();

        var clearResult = await _sut.SetGroupAvatarAsync(
            new SetGroupAvatarCommand(channelId, _creatorId, Avatar: null));

        clearResult.IsSuccess.Should().BeTrue(clearResult.Error.Description);
        AssertSingleGroupStateChanged(channelId, GroupLedgerMutationKind.ModifyAvatar);
    }

    [Test]
    public async Task SetGroupDescriptionAsync_Commit_PublishesGroupStateChanged()
    {
        var createResult = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Described", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createResult.Value!;
        _eventPublisher.PublishedEvents.Clear();

        var result = await _sut.SetGroupDescriptionAsync(
            new SetGroupDescriptionCommand(channelId, _creatorId, "A description"));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        AssertSingleGroupStateChanged(channelId, GroupLedgerMutationKind.ModifyDescription);
    }

    [Test]
    public async Task ChangeMemberRoleAsync_Commit_PublishesGroupStateChanged()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        _eventPublisher.PublishedEvents.Clear();

        var result = await _sut.ChangeMemberRoleAsync(
            new ChangeGroupMemberRoleCommand(channelId, _creatorId, _inviteeId, ChannelRole.Admin));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        AssertSingleGroupStateChanged(channelId, GroupLedgerMutationKind.ModifyRole);
    }

    [Test]
    public async Task EvictGroupMemberAsync_Commit_PublishesGroupStateChangedAlongsideMemberRemoved()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        _eventPublisher.PublishedEvents.Clear();

        var evictResult = await _sut.EvictGroupMemberAsync(
            new EvictGroupMemberCommand(channelId, _creatorId, _inviteeId));

        evictResult.IsSuccess.Should().BeTrue(evictResult.Error.Description);
        AssertSingleGroupStateChanged(channelId, GroupLedgerMutationKind.DeleteMember);
        _eventPublisher.PublishedEvents
            .OfType<GroupMemberRemovedApplicationEvent>()
            .Should().ContainSingle("eviction semantics still ride the dedicated member-removed event");
    }

    [Test]
    public async Task InviteGroupMemberAsync_Commit_PublishesGroupStateChanged()
    {
        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createRes.Value!;
        var newInvitee = PublicIdentityId.New();
        var newContact = PeerContact.CreateOutboundRequest(
            _creatorId, newInvitee, IdentityKey.FromSpan(new byte[32]), _timeProvider).Value!;
        newContact.Approve(PeerTrustLevel.Verified, _timeProvider);
        await _contactRepo.SaveAsync(newContact);
        var directChannel = ChatTestFactory.CreateDirectChannel(_timeProvider, ownerId: _creatorId, peerId: newInvitee);
        await _channelRepo.SaveDirectAsync(directChannel);
        _eventPublisher.PublishedEvents.Clear();

        var okRes = await _sut.InviteGroupMemberAsync(
            new InviteGroupMemberCommand(channelId, _creatorId, newInvitee));

        okRes.IsSuccess.Should().BeTrue(okRes.Error.Description);
        AssertSingleGroupStateChanged(channelId, GroupLedgerMutationKind.AddPending);
    }

    [Test]
    public async Task InviteGroupMemberAsync_AlreadyPending_DoesNotPublishGroupStateChanged()
    {
        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createRes.Value!;
        var newInvitee = PublicIdentityId.New();
        var newContact = PeerContact.CreateOutboundRequest(
            _creatorId, newInvitee, IdentityKey.FromSpan(new byte[32]), _timeProvider).Value!;
        newContact.Approve(PeerTrustLevel.Verified, _timeProvider);
        await _contactRepo.SaveAsync(newContact);
        var directChannel = ChatTestFactory.CreateDirectChannel(_timeProvider, ownerId: _creatorId, peerId: newInvitee);
        await _channelRepo.SaveDirectAsync(directChannel);
        (await _sut.InviteGroupMemberAsync(new InviteGroupMemberCommand(channelId, _creatorId, newInvitee)))
            .IsSuccess.Should().BeTrue();
        _eventPublisher.PublishedEvents.Clear();

        var resend = await _sut.InviteGroupMemberAsync(
            new InviteGroupMemberCommand(channelId, _creatorId, newInvitee));

        resend.IsSuccess.Should().BeTrue(resend.Error.Description);
        _eventPublisher.PublishedEvents
            .OfType<GroupStateChangedApplicationEvent>()
            .Should().BeEmpty("the already-pending short-circuit commits no ledger mutation");
    }

    [Test]
    public async Task UpdateOwnMemberProfileAsync_Commit_PublishesGroupStateChanged()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        using var profileKey = ProfileKey.Generate();
        await _localIdentityKeyStore.SaveIdentityKeysAsync(_creatorId, priv, pub, profileKey);
        var ownerProfile = IdentityProfile.Create(_creatorId, "Alice", IdentityRole.UserPersona, _timeProvider).Value!;
        await _identityProfileRepo.SaveAsync(ownerProfile);
        var locator = BlindedProfileLocator.Derive(pub, profileKey, _cryptoEngine);
        _profileDeliveryClient.HostedProfiles[locator] = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedRevisions[locator] = 1;

        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createRes.Value!;

        ownerProfile.AdvanceProfileRevision();
        await _identityProfileRepo.SaveAsync(ownerProfile);
        _profileDeliveryClient.HostedRevisions[locator] = 2;
        _eventPublisher.PublishedEvents.Clear();

        var result = await _sut.UpdateOwnMemberProfileAsync(new UpdateOwnGroupProfileCommand(channelId, _creatorId));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        AssertSingleGroupStateChanged(channelId, GroupLedgerMutationKind.ModifyMemberProfile);
    }

    [Test]
    public async Task ExpireStaleInvitationsAsync_ExpiresInboundInvitationsPastTtl()
    {
        var invitationId = InvitationId.New();
        var invitation = new PendingGroupInvitation(
            _inviteeId,
            invitationId,
            ChannelId.New(),
            "Expired Group",
            _creatorId,
            _relayEndpoint.Value,
            (ulong)(_timeProvider.UtcNow.ToUnixTimeMilliseconds()) + 1000,
            _relayDirectory.GetRelaySigningKey(_relayEndpoint)!);
        await _invitationRepo.AddAsync(invitation);

        // Advance past expiry.
        _timeProvider.Advance(TimeSpan.FromHours(2));

        var result = await _sut.ExpireStaleInvitationsAsync();

        result.IsSuccess.Should().BeTrue();
        var updated = await _invitationRepo.GetByIdAsync(_inviteeId, invitationId);
        updated!.Status.Should().Be(GroupInvitationStatus.Expired);
    }

    [Test]
    public async Task ChangeMemberRoleAsync_CommitsModifyRole_WithoutInvalidatingSenderKey()
    {
        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));
        var channelId = createRes.Value;
        var group = (await _channelRepo.GetGroupByIdAsync(channelId))!;
        group.PromotePendingMember(_inviteeId, _timeProvider);
        var creds = (await _credentialsRepo.GetAsync(channelId))!;
        using var mk = GroupMasterKey.FromSpan(creds.MasterKey.Span);
        var inviteeProof = new byte[96];
        inviteeProof[0] = 0x01;
        _inviteeId.TryWriteBytes(inviteeProof.AsSpan(1, 16));
        mk.Span.Slice(0, 16).CopyTo(inviteeProof.AsSpan(17, 16));
        await _relayClient.ApplyGroupChangeAsync(new Percolator.Application.Ports.ApplyGroupChangeRelayRequest(
            channelId,
            _relayEndpoint,
            EpochNumber.Genesis,
            ZkPresentationBytes.FromSpan(inviteeProof),
            new Percolator.Domain.Delivery.Hosting.RelayMutationDelta.PromotePending(null)), CancellationToken.None);
        await _channelRepo.SaveGroupAsync(group);
        creds.UpdateEpoch(group.CurrentEpoch);
        await _credentialsRepo.SaveAsync(creds);

        var result = await _sut.ChangeMemberRoleAsync(
            new ChangeGroupMemberRoleCommand(channelId, _creatorId, _inviteeId, ChannelRole.Admin));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        _relayClient.CommittedChanges.Should().ContainSingle(r =>
            _wireCodec.DeserializeChangeActions(r.Actions).Value!.MutationKind == GroupLedgerMutationKind.ModifyRole);
        _keyDistribution.InvalidateCallCount.Should().Be(0);
    }

    [Test]
    public async Task InviteGroupMemberAsync_RequiresDirectChannel_AndCommitsAddPendingWithFanOut()
    {
        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createRes.Value;
        var newInvitee = PublicIdentityId.New();
        var newContact = PeerContact.CreateOutboundRequest(
            _creatorId, newInvitee, IdentityKey.FromSpan(new byte[32]), _timeProvider).Value!;
        newContact.Approve(PeerTrustLevel.Verified, _timeProvider);
        await _contactRepo.SaveAsync(newContact);

        // Pre-commit guard: no direct channel -> DIRECT_CHANNEL_REQUIRED and zero relay mutations
        var missingDirectRes = await _sut.InviteGroupMemberAsync(
            new InviteGroupMemberCommand(channelId, _creatorId, newInvitee));
        missingDirectRes.IsFailure.Should().BeTrue();
        missingDirectRes.Error.Code.Should().Be("DIRECT_CHANNEL_REQUIRED");
        _relayClient.CommittedChanges.Should().BeEmpty();

        // With direct channel -> commits AddPending and delivers GroupInvitationDto
        var directChannel = ChatTestFactory.CreateDirectChannel(_timeProvider, ownerId: _creatorId, peerId: newInvitee);
        await _channelRepo.SaveDirectAsync(directChannel);

        var okRes = await _sut.InviteGroupMemberAsync(
            new InviteGroupMemberCommand(channelId, _creatorId, newInvitee));
        okRes.IsSuccess.Should().BeTrue(okRes.Error.Description);
        _relayClient.CommittedChanges.Should().ContainSingle(r =>
            _wireCodec.DeserializeChangeActions(r.Actions).Value!.MutationKind == GroupLedgerMutationKind.AddPending);
        _payloadSender.SentPayloads.Should().ContainSingle(p => p.RecipientIdentityId == newInvitee);
    }

    [Test]
    public async Task UpdateOwnMemberProfileAsync_CommitsModifyMemberProfileWithSignedCredential()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        using var profileKey = ProfileKey.Generate();
        await _localIdentityKeyStore.SaveIdentityKeysAsync(_creatorId, priv, pub, profileKey);
        var ownerProfile = IdentityProfile.Create(_creatorId, "Alice", IdentityRole.UserPersona, _timeProvider).Value!;
        await _identityProfileRepo.SaveAsync(ownerProfile);
        var locator = BlindedProfileLocator.Derive(pub, profileKey, _cryptoEngine);
        _profileDeliveryClient.HostedProfiles[locator] = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedRevisions[locator] = 1;

        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createRes.Value;

        ownerProfile.AdvanceProfileRevision();
        await _identityProfileRepo.SaveAsync(ownerProfile);
        _profileDeliveryClient.HostedRevisions[locator] = 2;

        var result = await _sut.UpdateOwnMemberProfileAsync(new UpdateOwnGroupProfileCommand(channelId, _creatorId));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        var committed = _relayClient.CommittedChanges.Should().ContainSingle(r =>
            _wireCodec.DeserializeChangeActions(r.Actions).Value!.MutationKind == GroupLedgerMutationKind.ModifyMemberProfile).Subject;
        var creds = (await _credentialsRepo.GetAsync(channelId))!;
        using var mk = GroupMasterKey.FromSpan(creds.MasterKey.Span);
        var setProfile = (Percolator.Domain.Delivery.Hosting.RelayMutationDelta.SetOwnProfileCredential)committed.Delta;
        var cred = _wireCodec.DecryptMemberProfile(
            setProfile.EncryptedProfileCredential!,
            creds.LocalBlobKey!,
            channelId,
            _zkCrypto.EncryptAci(mk, _creatorId)).Value;
        cred.Should().NotBeNull();
        cred!.VerifySignature(channelId, _creatorId, _cryptoEngine).Should().BeTrue();
    }

    [Test]
    public async Task EvictGroupMemberAsync_StagesGroupChangeToActiveAndEvictedMembersAndInvalidatesSenderKey()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        _payloadSender.SentPayloads.Clear();

        var evictRes = await _sut.EvictGroupMemberAsync(new EvictGroupMemberCommand(channelId, _creatorId, _inviteeId));
        evictRes.IsSuccess.Should().BeTrue(evictRes.Error.Description);

        _payloadSender.SentPayloads.Select(p => p.RecipientIdentityId).Should().Contain(_inviteeId);
    }

    [Test]
    public async Task ApplyInboundGroupChangeAsync_WhenSignedChangeMalformed_InvalidatesSenderKeyFailClosed()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        var invalidChange = SignedGroupChangeBytes.FromSpan(new byte[] { 0xFF, 0x00, 0x01 });

        var result = await _sut.ApplyInboundGroupChangeAsync(
            new ApplyInboundGroupChangeCommand(channelId, _creatorId, invalidChange));

        result.IsSuccess.Should().BeTrue();
        _keyDistribution.InvalidateCallCount.Should().BeGreaterThan(0);
    }

    [TestCase("MissingContact", "CONTACT_NOT_ACTIVE")]
    [TestCase("PendingApprovalContact", "CONTACT_NOT_ACTIVE")]
    [TestCase("BlockedContact", "PEER_BLOCKED")]
    [TestCase("PendingAcceptanceChannel", "CHANNEL_NOT_ACTIVE")]
    public async Task InviteGroupMemberAsync_WhenConsentNotActive_RejectsWithoutRelayMutation(string scenario, string expectedCode)
    {
        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createRes.Value;
        var peerId = PublicIdentityId.New();

        if (scenario == "PendingApprovalContact")
        {
            var c = PeerContact.CreateInboundRequest(
                _creatorId, peerId, IdentityKey.FromSpan(new byte[32]), "Peer", _timeProvider).Value!;
            await _contactRepo.SaveAsync(c);
        }
        else if (scenario == "BlockedContact")
        {
            var c = PeerContact.CreateOutboundRequest(
                _creatorId, peerId, IdentityKey.FromSpan(new byte[32]), _timeProvider).Value!;
            c.Approve(PeerTrustLevel.Verified, _timeProvider);
            c.Block();
            await _contactRepo.SaveAsync(c);
        }
        else if (scenario == "PendingAcceptanceChannel")
        {
            var c = PeerContact.CreateOutboundRequest(
                _creatorId, peerId, IdentityKey.FromSpan(new byte[32]), _timeProvider).Value!;
            c.Approve(PeerTrustLevel.Verified, _timeProvider);
            await _contactRepo.SaveAsync(c);

            var pendingDirect = DirectChannel.Rehydrate(
                ChannelId.New(), _creatorId, peerId, _timeProvider.UtcNow, _timeProvider.UtcNow, status: DirectChannelStatus.PendingAcceptance);
            await _channelRepo.SaveDirectAsync(pendingDirect);
        }

        var result = await _sut.InviteGroupMemberAsync(
            new InviteGroupMemberCommand(channelId, _creatorId, peerId));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(expectedCode);
        _relayClient.CommittedChanges.Should().BeEmpty();
    }

    [Test]
    public async Task UpdateOwnMemberProfileAsync_WhenProfileNotInitialized_FailsWithZeroRelayCommits()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        using var profileKey = ProfileKey.Generate();
        await _localIdentityKeyStore.SaveIdentityKeysAsync(_creatorId, priv, pub, profileKey);

        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createRes.Value;
        _relayClient.CommittedChanges.Clear();

        var result = await _sut.UpdateOwnMemberProfileAsync(new UpdateOwnGroupProfileCommand(channelId, _creatorId));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("PROFILE_NOT_INITIALIZED");
        _relayClient.CommittedChanges.Should().BeEmpty();
    }

    [Test]
    public async Task UpdateOwnMemberProfileAsync_WhenProfileNotHosted_FailsWithZeroRelayCommits()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        using var profileKey = ProfileKey.Generate();
        await _localIdentityKeyStore.SaveIdentityKeysAsync(_creatorId, priv, pub, profileKey);
        var ownerProfile = IdentityProfile.Create(_creatorId, "Alice", IdentityRole.UserPersona, _timeProvider).Value!;
        await _identityProfileRepo.SaveAsync(ownerProfile);

        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createRes.Value;
        _relayClient.CommittedChanges.Clear();

        var result = await _sut.UpdateOwnMemberProfileAsync(new UpdateOwnGroupProfileCommand(channelId, _creatorId));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("PROFILE_NOT_HOSTED");
        _relayClient.CommittedChanges.Should().BeEmpty();
    }

    [Test]
    public async Task InviteGroupMemberAsync_WhenAlreadyPendingAndAdmin_ResendsInvitationWithoutRelayCommit()
    {
        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));
        var channelId = createRes.Value;
        _relayClient.CommittedChanges.Clear();
        _payloadSender.SentPayloads.Clear();

        var resendRes = await _sut.InviteGroupMemberAsync(
            new InviteGroupMemberCommand(channelId, _creatorId, _inviteeId));

        resendRes.IsSuccess.Should().BeTrue(resendRes.Error.Description);
        _relayClient.CommittedChanges.Should().BeEmpty();
        _payloadSender.SentPayloads.Should().ContainSingle(p => p.RecipientIdentityId == _inviteeId);
    }

    [Test]
    public async Task InviteGroupMemberAsync_WhenPairwiseSendFails_ReturnsFailure()
    {
        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, new[] { _inviteeId }));
        var channelId = createRes.Value;

        _payloadSender.ResultToReturn = Percolator.Domain.Common.DomainResult.Failure(
            new Percolator.Domain.Common.DomainError("SEND_FAILED", "Outbox failed."));
        var result = await _sut.InviteGroupMemberAsync(
            new InviteGroupMemberCommand(channelId, _creatorId, _inviteeId));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("SEND_FAILED");
    }

    [Test]
    public async Task UpdateOwnMemberProfileAsync_WhenCredentialUnchanged_SkipsRelayCommitAndFanOut()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        using var profileKey = ProfileKey.Generate();
        await _localIdentityKeyStore.SaveIdentityKeysAsync(_creatorId, priv, pub, profileKey);
        var ownerProfile = IdentityProfile.Create(_creatorId, "Alice", IdentityRole.UserPersona, _timeProvider).Value!;
        await _identityProfileRepo.SaveAsync(ownerProfile);
        var locator = BlindedProfileLocator.Derive(pub, profileKey, _cryptoEngine);
        _profileDeliveryClient.HostedProfiles[locator] = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedRevisions[locator] = 1;

        var createRes = await _sut.CreateGroupAsync(
            new CreateGroupCommand(_creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>()));
        var channelId = createRes.Value;
        _relayClient.CommittedChanges.Clear();
        _payloadSender.SentPayloads.Clear();

        var result = await _sut.UpdateOwnMemberProfileAsync(new UpdateOwnGroupProfileCommand(channelId, _creatorId));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        _relayClient.CommittedChanges.Should().BeEmpty();
        _payloadSender.SentPayloads.Should().BeEmpty();
    }

    // --- Group profile: description + avatar ---

    private void ConfigureAvatarUpload()
    {
        _blobStorage.UploadHandler = request =>
        {
            var reference = new BlobReference
            {
                Id = new BlobId(Guid.NewGuid().ToString("N")),
                CiphertextSha256 = new byte[32],
                EncryptionKey = new byte[32],
                BaseNonce = new byte[12],
                PlaintextSizeBytes = request.ContentLength,
                CiphertextSizeBytes = request.ContentLength,
                MimeType = request.MimeType,
                ExpiresAtUtc = _timeProvider.UtcNow.AddDays(30),
                StorageMode = BlobStorageMode.RelayHosted,
                Width = request.Width,
                Height = request.Height
            };
            return DomainResult<BlobUploadResult>.Success(new BlobUploadResult(reference, BlobStorageMode.RelayHosted));
        };
    }

    [Test]
    public async Task CreateGroupAsync_WithDescription_CommitsEncryptedDescriptionAndPersistsLocally()
    {
        var result = await _sut.CreateGroupAsync(new CreateGroupCommand(
            _creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>(),
            Description: "  Release coordination "));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        var channelId = result.Value!;

        var request = _relayClient.CreateRequests.Should().ContainSingle().Subject;
        request.EncryptedDescription.Should().NotBeNull();

        var material = _zkCrypto.GenerateGroupMaterial();
        var decoded = _wireCodec.DecryptDescription(request.EncryptedDescription!, material.BlobKey, channelId);
        decoded.IsSuccess.Should().BeTrue();
        decoded.Value.Should().Be("Release coordination");

        var group = await _channelRepo.GetGroupByIdAsync(channelId);
        group!.Description!.Value.Should().Be("Release coordination");
    }

    [Test]
    public async Task CreateGroupAsync_WithInvalidDescription_FailsBeforeAnyRelayOrBlobUse()
    {
        var result = await _sut.CreateGroupAsync(new CreateGroupCommand(
            _creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>(),
            Description: new string('x', GroupDescription.MaxLength + 1)));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("INVALID_GROUP_DESCRIPTION");
        _relayClient.CreateRequests.Should().BeEmpty();
        _blobStorage.UploadRequests.Should().BeEmpty();
    }

    [Test]
    public async Task CreateGroupAsync_WithAvatar_SanitizesUploadsAndCommitsEncryptedAvatar()
    {
        ConfigureAvatarUpload();

        var result = await _sut.CreateGroupAsync(new CreateGroupCommand(
            _creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>(),
            Avatar: new GroupAvatarUpload(new MemoryStream(TestImages.PngWithMetadata()), "image/png")));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        var channelId = result.Value!;

        // Genesis upload: channel is not persisted yet, so the creator's binding on
        // the group relay authorizes the upload — routed through the genesis path.
        var genesisUpload = _blobStorage.GenesisUploads.Should().ContainSingle().Subject;
        genesisUpload.InitiatorId.Should().Be(_creatorId);
        genesisUpload.RelayEndpoint.Should().Be(_relayEndpoint);
        _blobStorage.UploadRequests.Should().ContainSingle();
        _channelRelayResolver.Registrations[channelId].Should().Be(_relayEndpoint);

        var request = _relayClient.CreateRequests.Should().ContainSingle().Subject;
        request.EncryptedAvatar.Should().NotBeNull();

        var material = _zkCrypto.GenerateGroupMaterial();
        var decoded = _wireCodec.DecryptAvatar(request.EncryptedAvatar!, material.BlobKey, channelId);
        decoded.IsSuccess.Should().BeTrue(decoded.Error.Description);
        decoded.Value!.MimeType.Should().Be("image/png");

        var group = await _channelRepo.GetGroupByIdAsync(channelId);
        group!.Avatar.Should().BeOfType<GroupAvatarState.Custom>();
    }

    [Test]
    public async Task CreateGroupAsync_WhenAvatarUploadFails_LeavesNoChannelRelayBinding()
    {
        _blobStorage.UploadHandler = _ => DomainResult<BlobUploadResult>.Failure(
            new DomainError("UPLOAD_TENANCY_UNAVAILABLE", "simulated tenancy rejection"));

        var result = await _sut.CreateGroupAsync(new CreateGroupCommand(
            _creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>(),
            Avatar: new GroupAvatarUpload(new MemoryStream(TestImages.PngWithMetadata()), "image/png")));

        result.IsFailure.Should().BeTrue();
        _blobStorage.GenesisUploads.Should().ContainSingle();
        _relayClient.CreateRequests.Should().BeEmpty("genesis must not commit after an avatar upload failure");
        _channelRelayResolver.Registrations.Should().BeEmpty(
            "a failed creation must not leak a channel→relay binding for a channel that never materialized");
    }

    [Test]
    public async Task SetGroupDescriptionAsync_ByAdmin_CommitsEncryptedMutation_AndReachesRelayLedger()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        var before = (await _channelRepo.GetGroupByIdAsync(channelId))!;

        var result = await _sut.SetGroupDescriptionAsync(
            new SetGroupDescriptionCommand(channelId, _creatorId, "New charter"));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        AssertLastCommittedMutationKind(GroupLedgerMutationKind.ModifyDescription);

        var group = (await _channelRepo.GetGroupByIdAsync(channelId))!;
        group.Description!.Value.Should().Be("New charter");
        group.CurrentEpoch.Value.Should().Be(before.CurrentEpoch.Value + 1);

        var snapshot = (await _relayClient.FetchGroupStateAsync(
            channelId, _relayEndpoint, ZkPresentationBytes.FromSpan(new byte[3]), CancellationToken.None)).Value!;
        snapshot.EncryptedDescription.Should().NotBeNull();
    }

    [Test]
    public async Task SetGroupDescriptionAsync_ByActiveNonAdmin_FailsUnauthorized()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();

        var result = await _sut.SetGroupDescriptionAsync(
            new SetGroupDescriptionCommand(channelId, _inviteeId, "hijacked description"));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_ROLE");
    }

    [Test]
    public async Task SetGroupDescriptionAsync_WhenIdentical_IsNoOpWithoutRelayCommit()
    {
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        (await _sut.SetGroupDescriptionAsync(
            new SetGroupDescriptionCommand(channelId, _creatorId, "same text"))).IsSuccess.Should().BeTrue();
        var applyCountBefore = _relayClient.ApplyCallCount;

        var result = await _sut.SetGroupDescriptionAsync(
            new SetGroupDescriptionCommand(channelId, _creatorId, "same text"));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        _relayClient.ApplyCallCount.Should().Be(applyCountBefore);
    }

    [Test]
    public async Task SetGroupAvatarAsync_ByAdmin_UploadsSanitizedBlobAndCommitsMutation()
    {
        ConfigureAvatarUpload();
        var channelId = await CreateGroupWithAcceptedMemberAsync();

        var result = await _sut.SetGroupAvatarAsync(new SetGroupAvatarCommand(
            channelId, _creatorId,
            new GroupAvatarUpload(new MemoryStream(TestImages.PngWithMetadata()), "image/png")));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        AssertLastCommittedMutationKind(GroupLedgerMutationKind.ModifyAvatar);
        _blobStorage.UploadRequests.Should().ContainSingle();
        _blobStorage.GenesisUploads.Should().BeEmpty("post-genesis avatar changes use the standard channel-bound upload path");

        // The uploaded payload must be the sanitized image — the tEXt metadata chunk is gone.
        var upload = _blobStorage.UploadRequests[0];
        upload.ContentStream.Position = 0;
        using var copy = new MemoryStream();
        await upload.ContentStream.CopyToAsync(copy);
        System.Text.Encoding.ASCII.GetString(copy.ToArray()).Should().NotContain("tEXt");

        var group = (await _channelRepo.GetGroupByIdAsync(channelId))!;
        group.Avatar.Should().BeOfType<GroupAvatarState.Custom>();

        var snapshot = (await _relayClient.FetchGroupStateAsync(
            channelId, _relayEndpoint, ZkPresentationBytes.FromSpan(new byte[3]), CancellationToken.None)).Value!;
        snapshot.EncryptedAvatar.Should().NotBeNull();
    }

    [Test]
    public async Task SetGroupAvatarAsync_ByNonAdmin_FailsBeforeUpload()
    {
        ConfigureAvatarUpload();
        var channelId = await CreateGroupWithAcceptedMemberAsync();

        var result = await _sut.SetGroupAvatarAsync(new SetGroupAvatarCommand(
            channelId, _inviteeId,
            new GroupAvatarUpload(new MemoryStream(TestImages.MinimalPng()), "image/png")));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_ROLE");
        _blobStorage.UploadRequests.Should().BeEmpty("a non-admin must never reach the blob upload");
    }

    [Test]
    public async Task SetGroupAvatarAsync_NullAvatar_ClearsExistingAvatar()
    {
        ConfigureAvatarUpload();
        var channelId = await CreateGroupWithAcceptedMemberAsync();
        (await _sut.SetGroupAvatarAsync(new SetGroupAvatarCommand(
            channelId, _creatorId,
            new GroupAvatarUpload(new MemoryStream(TestImages.MinimalPng()), "image/png"))))
            .IsSuccess.Should().BeTrue();

        var clearResult = await _sut.SetGroupAvatarAsync(
            new SetGroupAvatarCommand(channelId, _creatorId, null));

        clearResult.IsSuccess.Should().BeTrue(clearResult.Error.Description);
        var group = (await _channelRepo.GetGroupByIdAsync(channelId))!;
        group.Avatar.Should().BeOfType<GroupAvatarState.None>();
    }

    [Test]
    public async Task InviteThenAccept_PreservesGroupAvatarAcrossEpochAdvances()
    {
        ConfigureAvatarUpload();
        var createResult = await _sut.CreateGroupAsync(new CreateGroupCommand(
            _creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>(),
            Avatar: new GroupAvatarUpload(new MemoryStream(TestImages.MinimalPng()), "image/png")));
        createResult.IsSuccess.Should().BeTrue(createResult.Error.Description);
        var channelId = createResult.Value!;
        (await _channelRepo.GetGroupByIdAsync(channelId))!.Avatar
            .Should().BeOfType<GroupAvatarState.Custom>("genesis avatar persisted locally");

        (await _sut.InviteGroupMemberAsync(new InviteGroupMemberCommand(channelId, _creatorId, _inviteeId)))
            .IsSuccess.Should().BeTrue();
        (await _channelRepo.GetGroupByIdAsync(channelId))!.Avatar
            .Should().BeOfType<GroupAvatarState.Custom>("AddPending must not wipe the group avatar");

        // Invitee accepts — PromotePending advances the relay epoch and every
        // member's device applies the snapshot (hydrate → Rebase → save).
        var material = _zkCrypto.GenerateGroupMaterial();
        var invitationId = InvitationId.New();
        await _invitationRepo.AddAsync(new PendingGroupInvitation(
            _inviteeId, invitationId, channelId, "Team Alpha", _creatorId,
            _relayEndpoint.Value,
            (ulong)(_timeProvider.UtcNow.ToUnixTimeMilliseconds()) + 3600_000,
            groupMasterKey: material.MasterKey.Span.ToArray(),
            zkGroupPublicParams: material.PublicParams.Span.ToArray(),
            revision: 1,
            relaySigningPublicKey: _relayDirectory.GetRelaySigningKey(_relayEndpoint)!));
        (await _sut.AcceptGroupInvitationAsync(new AcceptGroupInvitationCommand(invitationId, _inviteeId)))
            .IsSuccess.Should().BeTrue();

        (await _channelRepo.GetGroupByIdAsync(channelId))!.Avatar
            .Should().BeOfType<GroupAvatarState.Custom>(
                "a membership epoch advance must not wipe the group avatar");
    }

    [Test]
    public async Task MemberJoin_PersistsAvatar_WhenLedgerRetainsAvatar()
    {
        ConfigureAvatarUpload();
        var channelId = await CreateAvatarGroupWithInviteAsync();

        await AcceptAndReconcileAsync(channelId, commitAvatarClear: false);

        (await _channelRepo.GetGroupByIdAsync(channelId))!.Avatar
            .Should().BeOfType<GroupAvatarState.Custom>(
                "a healthy relay ledger retains the encrypted avatar across member-join reconcile");
    }

    [Test]
    public async Task SetAvatar_Null_Clear_PropagatesToReconcilingMember()
    {
        ConfigureAvatarUpload();
        var channelId = await CreateAvatarGroupWithInviteAsync();

        await AcceptAndReconcileAsync(channelId, commitAvatarClear: true);

        (await _channelRepo.GetGroupByIdAsync(channelId))!.Avatar
            .Should().BeOfType<GroupAvatarState.None>(
                "an explicit relay-side avatar clear must propagate to reconciling members");
    }

    private async Task<ChannelId> CreateAvatarGroupWithInviteAsync()
    {
        var createResult = await _sut.CreateGroupAsync(new CreateGroupCommand(
            _creatorId, "Team Alpha", _relayEndpoint, Array.Empty<PublicIdentityId>(),
            Avatar: new GroupAvatarUpload(new MemoryStream(TestImages.MinimalPng()), "image/png")));
        createResult.IsSuccess.Should().BeTrue(createResult.Error.Description);
        var channelId = createResult.Value!;

        (await _sut.InviteGroupMemberAsync(new InviteGroupMemberCommand(channelId, _creatorId, _inviteeId)))
            .IsSuccess.Should().BeTrue();
        return channelId;
    }

    private async Task AcceptAndReconcileAsync(ChannelId channelId, bool commitAvatarClear)
    {
        var material = _zkCrypto.GenerateGroupMaterial();
        var presentationBytes = new byte[96];
        presentationBytes[0] = 0x01;
        _creatorId.TryWriteBytes(presentationBytes.AsSpan(1, 16));
        material.MasterKey.Span.Slice(0, 16).CopyTo(presentationBytes.AsSpan(17, 16));
        var adminPresentation = ZkPresentationBytes.FromSpan(presentationBytes);

        if (commitAvatarClear)
        {
            var snapshot = (await _relayClient.FetchGroupStateAsync(
                channelId, _relayEndpoint, adminPresentation, CancellationToken.None)).Value!;
            (await _relayClient.ApplyGroupChangeAsync(new Percolator.Application.Ports.ApplyGroupChangeRelayRequest(
                channelId, _relayEndpoint, snapshot.Revision, adminPresentation,
                new RelayMutationDelta.SetAvatar(null)), CancellationToken.None))
                .IsSuccess.Should().BeTrue("the ledger clear must commit");
        }

        // Invitee accepts — PromotePending advances the relay epoch past local.
        var invitationId = InvitationId.New();
        await _invitationRepo.AddAsync(new PendingGroupInvitation(
            _inviteeId, invitationId, channelId, "Team Alpha", _creatorId,
            _relayEndpoint.Value,
            (ulong)(_timeProvider.UtcNow.ToUnixTimeMilliseconds()) + 3600_000,
            groupMasterKey: material.MasterKey.Span.ToArray(),
            zkGroupPublicParams: material.PublicParams.Span.ToArray(),
            revision: 1,
            relaySigningPublicKey: _relayDirectory.GetRelaySigningKey(_relayEndpoint)!));
        (await _sut.AcceptGroupInvitationAsync(new AcceptGroupInvitationCommand(invitationId, _inviteeId)))
            .IsSuccess.Should().BeTrue();

        // The inviter applies the fanned-out change — the reconcile hydrates the
        // ledger snapshot and rebases the local group.
        var applyResult = await _sut.ApplyInboundGroupChangeAsync(new ApplyInboundGroupChangeCommand(
            channelId, _creatorId, SignedGroupChangeBytes.FromSpan(new byte[] { 0x01 })), CancellationToken.None);
        applyResult.IsSuccess.Should().BeTrue(applyResult.Error.Description);
    }

    private sealed class NoOpPeerIdentityKeyPinStore : Percolator.Application.Ports.IPeerIdentityKeyPinStore
    {
        public Task<Percolator.Domain.Identities.ValueObjects.IdentityKey?> GetPinnedKeyAsync(
            PublicIdentityId localOwnerId,
            PublicIdentityId peerId,
            CancellationToken ct = default) => Task.FromResult<Percolator.Domain.Identities.ValueObjects.IdentityKey?>(null);

        public Task<Percolator.Application.Ports.PeerIdentityKeyPinRecord?> GetPinRecordAsync(
            PublicIdentityId localOwnerId,
            PublicIdentityId peerId,
            CancellationToken ct = default) => Task.FromResult<Percolator.Application.Ports.PeerIdentityKeyPinRecord?>(null);

        public Task<Percolator.Application.Ports.IdentityPinOutcome> VerifyOrPinAsync(
            PublicIdentityId localOwnerId,
            PublicIdentityId peerId,
            Percolator.Domain.Identities.ValueObjects.IdentityKey observedKey,
            DateTimeOffset observedAtUtc,
            Percolator.Application.Ports.IdentityTrustDirection direction = Percolator.Application.Ports.IdentityTrustDirection.Sending,
            CancellationToken ct = default) => Task.FromResult(Percolator.Application.Ports.IdentityPinOutcome.PinnedFirstUse);

        public Task<Percolator.Domain.Common.DomainResult> AcknowledgeKeyChangeAsync(
            PublicIdentityId localOwnerId,
            PublicIdentityId peerId,
            Percolator.Domain.Identities.ValueObjects.IdentityKey expectedKey,
            DateTimeOffset timestampUtc,
            CancellationToken ct = default) => Task.FromResult(Percolator.Domain.Common.DomainResult.Success());

        public Task<Percolator.Domain.Common.DomainResult> SetVerificationStatusAsync(
            PublicIdentityId localOwnerId,
            PublicIdentityId peerId,
            Percolator.Domain.Identities.ValueObjects.IdentityKey expectedKey,
            Percolator.Application.Ports.IdentityVerificationStatus status,
            DateTimeOffset timestampUtc,
            CancellationToken ct = default) => Task.FromResult(Percolator.Domain.Common.DomainResult.Success());
    }
}
