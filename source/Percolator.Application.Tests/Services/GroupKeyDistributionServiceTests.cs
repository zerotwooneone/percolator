using System.Buffers.Binary;
using Percolator.Application.Services;
using Percolator.Application.Sessions;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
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
    private InMemoryGroupSenderKeyRepository _senderRepo = null!;
    private InMemoryGroupReceiverSessionRepository _receiverRepo = null!;
    private InMemorySenderKeyDistributionRepository _distributionRepo = null!;
    private InMemoryRatchetSessionRepository _ratchetSessionRepo = null!;
    private InMemoryChannelRepository _channelRepo = null!;
    private FakePayloadSender _payloadSender = null!;
    private ApplicationTestCryptoEngine _cryptoEngine = null!;
    private FakePreKeyBundleProvider _preKeyBundleProvider = null!;
    private FakeHandshakeService _handshakeService = null!;
    private TestDateTimeProvider _timeProvider = null!;
    private InMemoryPeerContactRepository _contactRepo = null!;
    private GroupKeyDistributionService _service = null!;

    private ChannelId _channelId;
    private PublicIdentityId _senderId;
    private PublicIdentityId _member1;
    private PublicIdentityId _member2;
    private PublicIdentityId _invitedMember;

    [SetUp]
    public void SetUp()
    {
        _senderRepo = new InMemoryGroupSenderKeyRepository();
        _receiverRepo = new InMemoryGroupReceiverSessionRepository();
        _distributionRepo = new InMemorySenderKeyDistributionRepository();
        _ratchetSessionRepo = new InMemoryRatchetSessionRepository();
        _channelRepo = new InMemoryChannelRepository();
        _payloadSender = new FakePayloadSender();
        _cryptoEngine = new ApplicationTestCryptoEngine();
        _preKeyBundleProvider = new FakePreKeyBundleProvider();
        _handshakeService = new FakeHandshakeService();
        _timeProvider = new TestDateTimeProvider();
        _contactRepo = new InMemoryPeerContactRepository();

        _service = new GroupKeyDistributionService(
            _senderRepo,
            _receiverRepo,
            _distributionRepo,
            _ratchetSessionRepo,
            _channelRepo,
            _payloadSender,
            _cryptoEngine,
            _preKeyBundleProvider,
            _handshakeService,
            _timeProvider,
            new PrimaryLocalDeviceContext(),
            _contactRepo);

        _channelId = ChannelId.New();
        _senderId = PublicIdentityId.New();
        _member1 = PublicIdentityId.New();
        _member2 = PublicIdentityId.New();
        _invitedMember = PublicIdentityId.New();
    }

    /// <summary>
    /// Builds a group where the sender is the active admin, member1/member2 have been promoted
    /// to active, and invitedMember is still in the Invited state.
    /// </summary>
    private GroupChannel BuildActiveGroup()
    {
        var genesisResult = GroupChannel.CreateGenesis(
            _channelId,
            _senderId,
            "Test Group",
            _timeProvider,
            RelayEndpoint.Parse("percolator://relay.example.com"),
            initialInvitees: new[] { _member1, _member2, _invitedMember });
        genesisResult.IsSuccess.Should().BeTrue();
        var group = genesisResult.Value!;

        group.PromotePendingMember(_member1, _timeProvider).IsSuccess.Should().BeTrue();
        group.PromotePendingMember(_member2, _timeProvider).IsSuccess.Should().BeTrue();
        return group;
    }

    [Test]
    public async Task EnsureSenderKeyDistributedAsync_NoRatchet_GeneratesRatchetAndDistributesToActiveMembersOnly()
    {
        var group = BuildActiveGroup();

        var result = await _service.EnsureSenderKeyDistributedAsync(group, _senderId);

        result.IsSuccess.Should().BeTrue();

        var savedRatchet = await _senderRepo.GetSenderKeyRatchetAsync(_channelId, _senderId, DeviceId.Primary);
        savedRatchet.Should().NotBeNull();

        // Sent only to the two active members — never to the invited member or self.
        _payloadSender.SentPayloads.Should().HaveCount(2);
        var recipients = _payloadSender.SentPayloads.Select(p => p.RecipientIdentityId).ToList();
        recipients.Should().Contain(_member1);
        recipients.Should().Contain(_member2);
        recipients.Should().NotContain(_invitedMember);
        recipients.Should().NotContain(_senderId);

        var payload = _payloadSender.SentPayloads[0].Payload;
        payload.Length.Should().Be(GroupKeyDistributionService.DistributionPayloadLength);
        payload.Span[0].Should().Be(0x01);

        // Distribution recorded for each recipient.
        _distributionRepo.AllRecords.Should().HaveCount(2);

        // Pairwise sessions established on demand (no contact-approval ceremony).
        _preKeyBundleProvider.FetchCount.Should().Be(2);
        _handshakeService.InitiateCount.Should().Be(2);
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
        // member1 has two registered devices; member2 falls back to primary only.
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

        // member1 links a secondary device after initial distribution.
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
        _payloadSender.SentPayloads.Should().HaveCount(3, "only the newly registered device is missing the chain");
        var newPayload = _payloadSender.SentPayloads.Last();
        newPayload.RecipientIdentityId.Should().Be(_member1);
        newPayload.RecipientDeviceId.Should().Be(secondaryDevice);
    }

    [Test]
    public async Task EnsureSenderKeyDistributedAsync_RecipientAlreadyDistributed_SkipsRecipient()
    {
        var group = BuildActiveGroup();

        // First distribution populates records for both members.
        (await _service.EnsureSenderKeyDistributedAsync(group, _senderId)).IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().HaveCount(2);

        // Second distribution: no one is missing the current chain.
        var result = await _service.EnsureSenderKeyDistributedAsync(group, _senderId);
        result.IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().HaveCount(2, "no additional SKDMs should be sent");
    }

    [Test]
    public async Task EnsureSenderKeyDistributedAsync_ExistingPairwiseSession_DoesNotReHandshake()
    {
        var group = BuildActiveGroup();

        // Pre-populate an existing pairwise session for member1.
        using var chainKey = ChainKey.FromSpan(new byte[32]);
        var (signingPriv, signingPub) = _cryptoEngine.GenerateEphemeralKeyPair();
        var existingSession = new DirectRatchetSession(
            _senderId,
            DeviceId.Primary,
            _member1,
            DeviceId.Primary,
            rootKey: chainKey,
            sendingChainKey: null,
            receivingChainKey: null);
        await _ratchetSessionRepo.SaveSessionAsync(existingSession);

        var result = await _service.EnsureSenderKeyDistributedAsync(group, _senderId);

        result.IsSuccess.Should().BeTrue();
        // Only member2 needed an on-demand session.
        _handshakeService.InitiateCount.Should().Be(1);
    }

    [Test]
    public async Task InvalidateSenderKeyAsync_DeletesRatchetAndClearsDistributionRecords()
    {
        var group = BuildActiveGroup();

        (await _service.EnsureSenderKeyDistributedAsync(group, _senderId)).IsSuccess.Should().BeTrue();
        _distributionRepo.AllRecords.Should().HaveCount(2);
        (await _senderRepo.GetSenderKeyRatchetAsync(_channelId, _senderId, DeviceId.Primary)).Should().NotBeNull();

        var result = await _service.InvalidateSenderKeyAsync(_channelId, _senderId);

        result.IsSuccess.Should().BeTrue();
        (await _senderRepo.GetSenderKeyRatchetAsync(_channelId, _senderId, DeviceId.Primary)).Should().BeNull();
        _distributionRepo.AllRecords.Should().BeEmpty();
    }

    [Test]
    public async Task LazyRotation_AfterInvalidation_NextEnsureCreatesFreshChain()
    {
        var group = BuildActiveGroup();

        (await _service.EnsureSenderKeyDistributedAsync(group, _senderId)).IsSuccess.Should().BeTrue();
        var firstRatchet = await _senderRepo.GetSenderKeyRatchetAsync(_channelId, _senderId, DeviceId.Primary);
        var firstKeyId = firstRatchet!.KeyId;

        await _service.InvalidateSenderKeyAsync(_channelId, _senderId);

        var beforeCount = _payloadSender.SentPayloads.Count;
        (await _service.EnsureSenderKeyDistributedAsync(group, _senderId)).IsSuccess.Should().BeTrue();

        var secondRatchet = await _senderRepo.GetSenderKeyRatchetAsync(_channelId, _senderId, DeviceId.Primary);
        secondRatchet.Should().NotBeNull();
        byte[] firstChain = new byte[32];
        byte[] secondChain = new byte[32];
        firstRatchet.TryExportChainKey(firstChain).Should().BeTrue();
        secondRatchet!.TryExportChainKey(secondChain).Should().BeTrue();
        secondChain.Should().NotBeEquivalentTo(firstChain);
        // All active members receive the fresh chain again.
        _payloadSender.SentPayloads.Count.Should().Be(beforeCount + 2);
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_RecipientNotActiveMember_RejectedWithoutSavingSession()
    {
        var group = BuildActiveGroup();
        await _channelRepo.SaveGroupAsync(group);
        var outsider = PublicIdentityId.New();

        var payload = BuildDistributionPayload();
        var inboundContext = new InboundPayloadContext(
            _channelId,
            outsider, // recipient is not a member at all
            _senderId,
            DeviceId.Primary,
            AppId.SystemControl,
            payload,
            _timeProvider.UtcNow);

        var result = await _service.ProcessInboundDistributionAsync(inboundContext);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        (await _receiverRepo.GetReceiverSessionAsync(_channelId, _senderId, DeviceId.Primary)).Should().BeNull();
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_SenderNotActiveMember_RejectedWithoutSavingSession()
    {
        var group = BuildActiveGroup();
        await _channelRepo.SaveGroupAsync(group);
        var nonMemberAuthor = PublicIdentityId.New();

        var payload = BuildDistributionPayload();
        var inboundContext = new InboundPayloadContext(
            _channelId,
            _member1,
            nonMemberAuthor, // SKDM author is not an active member
            DeviceId.Primary,
            AppId.SystemControl,
            payload,
            _timeProvider.UtcNow);

        var result = await _service.ProcessInboundDistributionAsync(inboundContext);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        (await _receiverRepo.GetReceiverSessionAsync(_channelId, nonMemberAuthor, DeviceId.Primary)).Should().BeNull();
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_InvitedMemberRecipient_RejectedBeforeJoin()
    {
        var group = BuildActiveGroup();
        await _channelRepo.SaveGroupAsync(group);

        // The invited member has not yet promoted — accepting SKDMs pre-join must be impossible.
        var payload = BuildDistributionPayload();
        var inboundContext = new InboundPayloadContext(
            _channelId,
            _invitedMember,
            _senderId,
            DeviceId.Primary,
            AppId.SystemControl,
            payload,
            _timeProvider.UtcNow);

        var result = await _service.ProcessInboundDistributionAsync(inboundContext);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        (await _receiverRepo.GetReceiverSessionAsync(_channelId, _senderId, DeviceId.Primary)).Should().BeNull();
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_NoLocalGroup_RejectedWithoutSavingSession()
    {
        var payload = BuildDistributionPayload();
        var inboundContext = new InboundPayloadContext(
            _channelId,
            _member1,
            _senderId,
            DeviceId.Primary,
            AppId.SystemControl,
            payload,
            _timeProvider.UtcNow);

        var result = await _service.ProcessInboundDistributionAsync(inboundContext);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
    }

    [Test]
    public async Task ProcessInboundDistributionAsync_BothActiveMembers_SavesReceiverSession()
    {
        var group = BuildActiveGroup();
        await _channelRepo.SaveGroupAsync(group);

        var (_, signingPub) = _cryptoEngine.GenerateEphemeralKeyPair();
        var payload = BuildDistributionPayload(signingKeyBytes: signingPub.Span.ToArray());
        var inboundContext = new InboundPayloadContext(
            _channelId,
            _member1,
            _senderId,
            DeviceId.Primary,
            AppId.SystemControl,
            payload,
            _timeProvider.UtcNow);

        var result = await _service.ProcessInboundDistributionAsync(inboundContext);

        result.IsSuccess.Should().BeTrue();
        var session = await _receiverRepo.GetReceiverSessionAsync(_channelId, _senderId, DeviceId.Primary);
        session.Should().NotBeNull();
        session!.AuthorSigningKey!.Span.ToArray().Should().BeEquivalentTo(signingPub.Span.ToArray());
    }

    private byte[] BuildDistributionPayload(uint keyId = 1, uint iteration = 0, byte[]? signingKeyBytes = null)
    {
        byte[] payload = new byte[GroupKeyDistributionService.DistributionPayloadLength];
        payload[0] = 0x01;
        _channelId.TryWriteBytes(payload.AsSpan(1, 16));
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(17, 4), keyId);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(21, 4), iteration);

        byte[] chainBytes = new byte[32];
        chainBytes[0] = 0x42;
        chainBytes.CopyTo(payload.AsSpan(25, 32));

        var signing = signingKeyBytes ?? new byte[32];
        signing.CopyTo(payload.AsSpan(57, 32));
        return payload;
    }
}
