using Percolator.Application.Services;
using Percolator.Application.Sessions;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Services;

[TestFixture]
public sealed class GroupKeyDistributionServiceTests
{
    private FakeSignalGroupCipher _groupCipher = null!;
    private InMemorySenderKeyDistributionRepository _distributionRepo = null!;
    private InMemoryRatchetSessionRepository _ratchetSessionRepo = null!;
    private InMemoryChannelRepository _channelRepo = null!;
    private FakePayloadSender _payloadSender = null!;
    private ApplicationTestCryptoEngine _cryptoEngine = null!;
    private FakePreKeyBundleProvider _preKeyBundleProvider = null!;
    private FakeHandshakeService _handshakeService = null!;
    private TestDateTimeProvider _timeProvider = null!;
    private InMemoryPeerContactRepository _contactRepo = null!;
    private InMemoryPeerDeviceRegistrationStore _deviceRegistrationStore = null!;
    private GroupKeyDistributionService _service = null!;

    private static readonly DeviceId BootstrapDeviceId = new(7);

    private ChannelId _channelId;
    private PublicIdentityId _senderId;
    private PublicIdentityId _member1;
    private PublicIdentityId _member2;
    private PublicIdentityId _invitedMember;

    [SetUp]
    public void SetUp()
    {
        _groupCipher = new FakeSignalGroupCipher();
        _distributionRepo = new InMemorySenderKeyDistributionRepository();
        _ratchetSessionRepo = new InMemoryRatchetSessionRepository();
        _channelRepo = new InMemoryChannelRepository();
        _payloadSender = new FakePayloadSender();
        _cryptoEngine = new ApplicationTestCryptoEngine();
        _preKeyBundleProvider = new FakePreKeyBundleProvider();
        _preKeyBundleProvider.BundleToReturn = CreateBundle(BootstrapDeviceId);
        _preKeyBundleProvider.MirrorRequestedDeviceId = true;
        _handshakeService = new FakeHandshakeService();
        _timeProvider = new TestDateTimeProvider();
        _contactRepo = new InMemoryPeerContactRepository();
        _deviceRegistrationStore = new InMemoryPeerDeviceRegistrationStore();

        _service = new GroupKeyDistributionService(
            _groupCipher,
            _distributionRepo,
            _ratchetSessionRepo,
            _channelRepo,
            _payloadSender,
            _preKeyBundleProvider,
            _handshakeService,
            _timeProvider,
            new PrimaryLocalDeviceContext(),
            _contactRepo,
            _deviceRegistrationStore,
            _cryptoEngine,
            new FakeRelayAnonymousPreKeyClient(),
            new GroupSendEndorsementCoordinator(new InMemoryGroupSendEndorsementStore(), new FakeZkProofEngine(), new InMemoryGroupCredentialsRepository(), _channelRepo, _timeProvider),
            new InMemoryPeerIdentityKeyPinStore(),
            new FakeEventPublisher(),
            new NoOpChannelLockService(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GroupKeyDistributionService>.Instance);

        _channelId = ChannelId.New();
        _senderId = PublicIdentityId.New();
        _member1 = PublicIdentityId.New();
        _member2 = PublicIdentityId.New();
        _invitedMember = PublicIdentityId.New();
    }

    private static PreKeyBundle CreateBundle(DeviceId deviceId)
    {
        var keyBytes = new byte[32];
        keyBytes[0] = (byte)deviceId.Value;
        var proofBytes = new byte[64];
        proofBytes[0] = (byte)deviceId.Value;

        return new PreKeyBundle(
            deviceId,
            RegistrationId.GenerateRandom(),
            IdentityKey.FromSpan(keyBytes),
            DhPublicKey.FromSpan(keyBytes),
            DeviceLinkProof.FromSpan(proofBytes),
            SignedPreKeyId.First,
            PqPreKeyId.First,
            PqTestKeys.DummyPublicKey(),
            PqTestKeys.DummySignature());
    }

    private GroupChannel BuildActiveGroup()
    {
        var genesisResult = GroupChannel.CreateGenesis(
            _channelId,
            _senderId,
            "Test Group",
            _timeProvider,
            RelayEndpoint.Parse("percolator://relay.example.com"),
            initialInvitees: new[] { _member1, _member2, _invitedMember },
            relayIdentityId: PublicIdentityId.New());
        genesisResult.IsSuccess.Should().BeTrue();
        var group = genesisResult.Value!;

        group.PromotePendingMember(_member1, _timeProvider).IsSuccess.Should().BeTrue();
        group.PromotePendingMember(_member2, _timeProvider).IsSuccess.Should().BeTrue();
        return group;
    }

    private InboundPayloadContext BuildInboundDistributionContext(
        PublicIdentityId recipientId,
        PublicIdentityId authorId,
        byte[]? payload = null)
    {
        return new InboundPayloadContext(
            _channelId,
            recipientId,
            authorId,
            DeviceId.Primary,
            AppId.SystemControl,
            payload ?? _groupCipher.CreateDistributionPayloadForTest(_channelId),
            _timeProvider.UtcNow);
    }

    [Test]
    public async Task EnsureSenderKeyDistributedAsync_DistributesNativeSkdmToActiveMembersOnly()
    {
        var group = BuildActiveGroup();

        var result = await _service.EnsureSenderKeyDistributedAsync(group, _senderId);

        result.IsSuccess.Should().BeTrue();
        _groupCipher.CreateDistributionCallCount.Should().Be(1);
        _payloadSender.SentPayloads.Should().HaveCount(2);
        var recipients = _payloadSender.SentPayloads.Select(p => p.RecipientIdentityId).ToList();
        recipients.Should().Contain(_member1);
        recipients.Should().Contain(_member2);
        recipients.Should().NotContain(_invitedMember);
        recipients.Should().NotContain(_senderId);

        foreach (var sent in _payloadSender.SentPayloads)
        {
            sent.AppId.Should().Be(AppId.SystemControl);
            sent.Payload.Length.Should().Be(25);
            sent.Payload.Span[0].Should().Be(0x33);
        }

        _distributionRepo.AllRecords.Should().HaveCount(2);
        _distributionRepo.AllRecords.Select(r => r.ChainId.Value).Should().OnlyContain(id => id == 1);
        _preKeyBundleProvider.FetchCount.Should().Be(2);
        _preKeyBundleProvider.RequestedDeviceIds.Should().OnlyContain(device => device == null);
        _handshakeService.InitiateCount.Should().Be(2);
        _payloadSender.SentPayloads.Select(p => p.RecipientDeviceId).Should().OnlyContain(device => device == BootstrapDeviceId);
    }

    [Test]
    public async Task EnsureSenderKeyDistributedAsync_PeerWithMultipleRegisteredDevices_FansOutToEveryDevice()
    {
        var group = BuildActiveGroup();
        var secondaryDevice = new DeviceId(2);
        var contact = PeerContact.Rehydrate(
            _senderId,
            _member1,
            ContactNickname.Create("Member1", _member1),
            PeerTrustLevel.Tofu,
            ContactState.Active,
            _timeProvider.UtcNow,
            lastSeenAtUtc: null,
            primaryPublicKey: null,
            registeredDevices: new[] { DeviceId.Primary, secondaryDevice });
        await _contactRepo.SaveAsync(contact);

        var result = await _service.EnsureSenderKeyDistributedAsync(group, _senderId);

        result.IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().HaveCount(3);
        var member1Payloads = _payloadSender.SentPayloads.Where(p => p.RecipientIdentityId == _member1).ToList();
        member1Payloads.Should().HaveCount(2);
        member1Payloads.Select(p => p.RecipientDeviceId).Should().BeEquivalentTo(new[] { DeviceId.Primary, secondaryDevice });
        _distributionRepo.AllRecords.Should().HaveCount(3);
    }

    [Test]
    public async Task EnsureSenderKeyDistributedAsync_SecondRunAfterDeviceRegistration_DistributesOnlyToNewDevice()
    {
        var group = BuildActiveGroup();
        (await _service.EnsureSenderKeyDistributedAsync(group, _senderId)).IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().HaveCount(2);

        var secondaryDevice = new DeviceId(2);
        await _deviceRegistrationStore.UpsertAsync(
            _senderId,
            _member1,
            group.RelayIdentityId!.Value,
            secondaryDevice,
            RegistrationId.GenerateRandom());

        var result = await _service.EnsureSenderKeyDistributedAsync(group, _senderId);

        result.IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().HaveCount(3, "only the newly registered device is missing the chain");
        var newPayload = _payloadSender.SentPayloads.Last();
        newPayload.RecipientIdentityId.Should().Be(_member1);
        newPayload.RecipientDeviceId.Should().Be(secondaryDevice);
    }

    [Test]
    public async Task EnsureSenderKeyDistributedAsync_RecipientAlreadyDistributed_SkipsRecipient()
    {
        var group = BuildActiveGroup();

        (await _service.EnsureSenderKeyDistributedAsync(group, _senderId)).IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().HaveCount(2);

        var result = await _service.EnsureSenderKeyDistributedAsync(group, _senderId);

        result.IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().HaveCount(2, "no additional SKDMs should be sent");
    }

    [Test]
    public async Task EnsureSenderKeyDistributedAsync_ExistingPairwiseSession_DoesNotReHandshake()
    {
        var group = BuildActiveGroup();

        await _deviceRegistrationStore.UpsertAsync(
            _senderId,
            _member1,
            group.RelayIdentityId!.Value,
            DeviceId.Primary,
            RegistrationId.GenerateRandom());

        var existingSession = DirectRatchetSession.Rehydrate(
            _senderId,
            DeviceId.Primary,
            _member1,
            DeviceId.Primary,
            new DirectRatchetSessionSnapshot(
                new byte[32],
                0,
                null,
                [],
                IdentityKey.FromBytes(new byte[32]),
                IdentityKey.FromBytes(new byte[32]),
                DhPublicKey.FromBytes(new byte[32]),
                RatchetSessionOrigin.LocalAcked,
                PendingPreKey: null));
        var existingRecord = new DirectRatchetSessionRecord(
            _senderId, DeviceId.Primary, _member1, DeviceId.Primary, group.RelayIdentityId!.Value);
        existingRecord.InstallLocalInitiation(existingSession);
        await _ratchetSessionRepo.SaveRecordAsync(existingRecord);

        var result = await _service.EnsureSenderKeyDistributedAsync(group, _senderId);

        result.IsSuccess.Should().BeTrue();
        _handshakeService.InitiateCount.Should().Be(1, "only member2 needed an on-demand session");
    }

    [Test]
    public async Task EnsureSenderKeyDistributedAsync_BundleNotFound_RemovesStaleDeviceRegistrationsAndContinues()
    {
        var group = BuildActiveGroup();
        var relayIdentityId = group.RelayIdentityId!.Value;
        var secondaryDevice = new DeviceId(2);
        await _deviceRegistrationStore.UpsertAsync(_senderId, _member1, relayIdentityId, DeviceId.Primary, RegistrationId.GenerateRandom());
        await _deviceRegistrationStore.UpsertAsync(_senderId, _member1, relayIdentityId, secondaryDevice, RegistrationId.GenerateRandom());

        _preKeyBundleProvider.ErrorToReturn = new DomainError("PREKEY_BUNDLE_NOT_FOUND", "bundle gone");

        var result = await _service.EnsureSenderKeyDistributedAsync(group, _senderId);

        result.IsSuccess.Should().BeTrue();
        _deviceRegistrationStore.RemoveCount.Should().Be(2, "each dead device's stale registration is dropped");
        (await _deviceRegistrationStore.GetDeviceMapAsync(_senderId, _member1, relayIdentityId)).Should().BeEmpty();
        _payloadSender.SentPayloads.Should().BeEmpty();
        _distributionRepo.AllRecords.Should().BeEmpty("skipped targets are not marked distributed");
    }

    [Test]
    public async Task InvalidateSenderKeyAsync_InvalidatesNativeSenderKeyAndClearsDistributionRecords()
    {
        var group = BuildActiveGroup();

        (await _service.EnsureSenderKeyDistributedAsync(group, _senderId)).IsSuccess.Should().BeTrue();
        _distributionRepo.AllRecords.Should().HaveCount(2);

        var result = await _service.InvalidateSenderKeyAsync(_channelId, _senderId);

        result.IsSuccess.Should().BeTrue();
        _groupCipher.InvalidateCallCount.Should().Be(1);
        _distributionRepo.AllRecords.Should().BeEmpty();
    }

    [Test]
    public async Task LazyRotation_AfterInvalidation_NextEnsureCreatesFreshChainAndRedistributes()
    {
        var group = BuildActiveGroup();

        (await _service.EnsureSenderKeyDistributedAsync(group, _senderId)).IsSuccess.Should().BeTrue();
        _distributionRepo.AllRecords.Select(r => r.ChainId.Value).Should().OnlyContain(id => id == 1);

        await _service.InvalidateSenderKeyAsync(_channelId, _senderId);
        var beforeCount = _payloadSender.SentPayloads.Count;

        (await _service.EnsureSenderKeyDistributedAsync(group, _senderId)).IsSuccess.Should().BeTrue();

        _distributionRepo.AllRecords.Should().HaveCount(2);
        _distributionRepo.AllRecords.Select(r => r.ChainId.Value).Should().OnlyContain(id => id == 2);
        _payloadSender.SentPayloads.Count.Should().Be(beforeCount + 2);
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_RecipientNotActiveMember_RejectedBeforeCipherProcessing()
    {
        var group = BuildActiveGroup();
        await _channelRepo.SaveGroupAsync(group);
        var outsider = PublicIdentityId.New();

        var result = await _service.ProcessInboundDistributionAsync(
            BuildInboundDistributionContext(outsider, _senderId));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        _groupCipher.ProcessDistributionCallCount.Should().Be(0);
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_SenderNotActiveMember_RejectedBeforeCipherProcessing()
    {
        var group = BuildActiveGroup();
        await _channelRepo.SaveGroupAsync(group);
        var nonMemberAuthor = PublicIdentityId.New();

        var result = await _service.ProcessInboundDistributionAsync(
            BuildInboundDistributionContext(_member1, nonMemberAuthor));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        _groupCipher.ProcessDistributionCallCount.Should().Be(0);
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_InvitedMemberRecipient_RejectedBeforeJoin()
    {
        var group = BuildActiveGroup();
        await _channelRepo.SaveGroupAsync(group);

        var result = await _service.ProcessInboundDistributionAsync(
            BuildInboundDistributionContext(_invitedMember, _senderId));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        _groupCipher.ProcessDistributionCallCount.Should().Be(0);
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_NoLocalGroup_RejectedBeforeCipherProcessing()
    {
        var result = await _service.ProcessInboundDistributionAsync(
            BuildInboundDistributionContext(_member1, _senderId));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        _groupCipher.ProcessDistributionCallCount.Should().Be(0);
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_BothActiveMembers_ProcessesNativeDistributionMessage()
    {
        var group = BuildActiveGroup();
        await _channelRepo.SaveGroupAsync(group);

        var result = await _service.ProcessInboundDistributionAsync(
            BuildInboundDistributionContext(_member1, _senderId));

        result.IsSuccess.Should().BeTrue();
        _groupCipher.ProcessDistributionCallCount.Should().Be(1);
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_DistributionForDifferentChannel_Fails()
    {
        var group = BuildActiveGroup();
        await _channelRepo.SaveGroupAsync(group);
        var foreignPayload = _groupCipher.CreateDistributionPayloadForTest(ChannelId.New());

        var result = await _service.ProcessInboundDistributionAsync(
            BuildInboundDistributionContext(_member1, _senderId, foreignPayload));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("DISTRIBUTION_ID_MISMATCH");
    }
}
