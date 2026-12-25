using Percolator.Application.Handshake;
using Percolator.Application.Services;
using Percolator.Application.Ingress;
using Percolator.Application.Profiles;
using Percolator.Application.Routing;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Handshake;

[TestFixture]
public sealed class HandshakeServiceTests
{
    private InMemoryLocalIdentityKeyStore _identityKeyStore = null!;
    private InMemoryPrivatePreKeyStore _preKeyStore = null!;
    private InMemoryPeerContactRepository _contactRepo = null!;
    private ContactRequestCoordinator _coordinator = null!;
    private InMemoryRatchetSessionRepository _sessionRepo = null!;
    private InMemoryPendingHandshakeRepository _pendingHandshakeRepo = null!;
    private FakeHandshakeReplayFilter _replayFilter = null!;
    private InMemoryOutboxRepository _outboxRepo = null!;
    private ApplicationTestCryptoEngine _cryptoEngine = null!;
    private TestDateTimeProvider _timeProvider = null!;
    private AppRouter _appRouter = null!;
    private FakeEventPublisher _eventPublisher = null!;
    private FakeSessionWirePacker _wirePacker = null!;
    private InMemoryPeerMailboxRoutingRepository _routingRepo = null!;
    private RoutingCoordinator _routingCoordinator = null!;
    private InMemoryChannelRepository _channelRepo = null!;
    private InMemoryPeerDeviceRegistrationStore _deviceRegistrationStore = null!;
    private FakeLocalDeviceContext _localDeviceContext = null!;
    private NoOpGroupStateSynchronizer _groupStateSynchronizer = null!;
    private HandshakeInitiator _handshakeInitiator = null!;
    private HandshakeResponder _handshakeResponder = null!;

    private PublicIdentityId _aliceId;
    private DeviceId _aliceDeviceId;
    private byte[] _alicePrivKey = null!;
    private IdentityKey _aliceIdentityKey = null!;
    private static readonly PublicIdentityId TestRelayIdentityId = PublicIdentityId.New();
    private PublicIdentityId _bobId;
    private DeviceId _bobDeviceId;
    private byte[] _bobPrivKey = null!;
    private IdentityKey _bobIdentityKey = null!;

    [SetUp]
    public void SetUp()
    {
        _identityKeyStore = new InMemoryLocalIdentityKeyStore();
        _timeProvider = new TestDateTimeProvider();
        _preKeyStore = new InMemoryPrivatePreKeyStore(_timeProvider);
        _contactRepo = new InMemoryPeerContactRepository();
        _eventPublisher = new FakeEventPublisher();
        _coordinator = new ContactRequestCoordinator(_contactRepo, _timeProvider, _eventPublisher);
        _sessionRepo = new InMemoryRatchetSessionRepository();
        _pendingHandshakeRepo = new InMemoryPendingHandshakeRepository();
        _replayFilter = new FakeHandshakeReplayFilter();
        _outboxRepo = new InMemoryOutboxRepository();
        _cryptoEngine = new ApplicationTestCryptoEngine();
        _appRouter = new AppRouter();
        _wirePacker = new FakeSessionWirePacker();
        _routingRepo = new InMemoryPeerMailboxRoutingRepository();
        _routingCoordinator = new RoutingCoordinator(_routingRepo, _timeProvider);
        _channelRepo = new InMemoryChannelRepository();
        _deviceRegistrationStore = new InMemoryPeerDeviceRegistrationStore();
        _groupStateSynchronizer = new NoOpGroupStateSynchronizer();

        _localDeviceContext = new FakeLocalDeviceContext(DeviceId.Primary);

        _handshakeInitiator = new HandshakeInitiator(
            _identityKeyStore,
            _sessionRepo,
            _outboxRepo,
            _cryptoEngine,
            _timeProvider,
            _eventPublisher,
            _wirePacker,
            _routingCoordinator,
            _deviceRegistrationStore,
            _contactRepo,
            new Percolator.Application.Services.KeyedSemaphoreLockService());

        var gkd = new GroupKeyDistributionService(
            new FakeSignalGroupCipher(),
            new InMemorySenderKeyDistributionRepository(),
            _sessionRepo,
            _channelRepo,
            new FakePayloadSender(),
            new FakePreKeyBundleProvider(),
            _handshakeInitiator,
            _timeProvider,
            _localDeviceContext,
            _contactRepo,
            _deviceRegistrationStore,
            _cryptoEngine,
            new FakeRelayAnonymousPreKeyClient(),
            new GroupSendEndorsementCoordinator(new InMemoryGroupSendEndorsementStore(), new FakeZkProofEngine(), new InMemoryGroupCredentialsRepository(), _channelRepo, _timeProvider),
            new InMemoryPeerIdentityKeyPinStore(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GroupKeyDistributionService>.Instance);

        _handshakeResponder = new HandshakeResponder(
            _identityKeyStore,
            _preKeyStore,
            _contactRepo,
            _coordinator,
            _sessionRepo,
            _pendingHandshakeRepo,
            _replayFilter,
            _cryptoEngine,
            _timeProvider,
            _appRouter,
            _eventPublisher,
            _channelRepo,
            _localDeviceContext,
            _deviceRegistrationStore,
            gkd,
            new Percolator.Application.Groups.PendingGroupMembershipConfirmer(
                new Percolator.Application.Groups.GroupReconcileGate(_timeProvider),
                _groupStateSynchronizer,
                _channelRepo,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<Percolator.Application.Groups.PendingGroupMembershipConfirmer>.Instance,
                maxAttempts: 3,
                retryDelay: TimeSpan.FromMilliseconds(1)),
            new InMemoryPeerIdentityKeyPinStore(),
            new Percolator.Application.Services.KeyedSemaphoreLockService());

        _aliceId = PublicIdentityId.New();
        _aliceDeviceId = DeviceId.Primary;
        _alicePrivKey = new byte[32];
        _alicePrivKey[0] = 0xAA;
        byte[] alicePub = new byte[32];
        alicePub[0] = 0x0A;
        _aliceIdentityKey = IdentityKey.FromSpan(alicePub);
        _identityKeyStore.RegisterKey(_aliceId, EphemeralPrivateKey.FromSpan(_alicePrivKey), _aliceIdentityKey);

        _bobId = PublicIdentityId.New();
        _bobDeviceId = DeviceId.Primary;
        _bobPrivKey = new byte[32];
        _bobPrivKey[0] = 0xBB;
        byte[] bobPub = new byte[32];
        bobPub[0] = 0x0B;
        _bobIdentityKey = IdentityKey.FromSpan(bobPub);
        _identityKeyStore.RegisterKey(_bobId, EphemeralPrivateKey.FromSpan(_bobPrivKey), _bobIdentityKey);
    }

    /// <summary>AD for the initial 0-RTT handshake AEAD: IK_Alice (32) || IK_Bob (32) || PQPK_Bob (1569).</summary>
    private byte[] BuildHandshakeAd(PqPreKeyPublicBytes bobPqPreKeyPublic)
    {
        var ad = new byte[1633];
        _aliceIdentityKey.Span.CopyTo(ad.AsSpan(0, 32));
        _bobIdentityKey.Span.CopyTo(ad.AsSpan(32, 32));
        bobPqPreKeyPublic.Span.CopyTo(ad.AsSpan(64, 1569));
        return ad;
    }

    private PreKeyBundle CreateBobPreKeyBundle(
        out EphemeralPrivateKey bobSpkPriv,
        out EphemeralPrivateKey bobOpkPriv,
        out PqPreKeyMaterial bobPqMaterial)
    {
        var spkPair = _cryptoEngine.GenerateEphemeralKeyPair();
        bobSpkPriv = spkPair.PrivateKey;

        var opkPair = _cryptoEngine.GenerateEphemeralKeyPair();
        bobOpkPriv = opkPair.PrivateKey;

        var spkSig = _cryptoEngine.SignEd25519(_bobPrivKey, spkPair.PublicKey.Span);

        var (pqPriv, pqPub) = _cryptoEngine.GeneratePqPreKeyPair();
        var pqSig = DeviceLinkProof.FromBytes(_cryptoEngine.SignEd25519(_bobPrivKey, pqPub.Span));
        bobPqMaterial = new PqPreKeyMaterial(new PqPreKeyId(7), pqPriv, pqPub, pqSig);

        return new PreKeyBundle(
            _bobDeviceId,
            RegistrationId.GenerateRandom(),
            _bobIdentityKey,
            spkPair.PublicKey,
            DeviceLinkProof.FromBytes(spkSig),
            SignedPreKeyId.First,
            new PqPreKeyId(7),
            pqPub,
            pqSig,
            OneTimePreKeyId: 42,
            OneTimePreKey: opkPair.PublicKey);
    }

    /// <summary>Stores the bundle's ECC and PQ one-time pre-keys in Bob's local store.</summary>
    private async Task StoreBobPreKeysAsync(
        PreKeyBundle bobBundle,
        EphemeralPrivateKey bobSpkPriv,
        EphemeralPrivateKey bobOpkPriv,
        PqPreKeyMaterial bobPqMaterial)
    {
        await _preKeyStore.StoreSignedPreKeyAsync(_bobId, DeviceId.Primary, bobSpkPriv, bobBundle.SignedPreKey, bobBundle.SignedPreKeySignature);
        await _preKeyStore.StoreOneTimePreKeysAsync(_bobId, DeviceId.Primary, [new OneTimePreKeyMaterial(42, bobOpkPriv, bobBundle.OneTimePreKey!)]);
        await _preKeyStore.StorePqOneTimePreKeysAsync(_bobId, DeviceId.Primary, [bobPqMaterial]);
        // The store clones; the test-owned original must not linger.
        bobPqMaterial.PrivateKey.Dispose();
    }

    [Test]
    public async Task InitiateHandshakeAsync_CreatesOutboundSession_AndEnqueuesOutboxJob()
    {
        // Arrange
        var bobBundle = CreateBobPreKeyBundle(out _, out _, out var pqMaterial);
        pqMaterial.PrivateKey.Dispose();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value;

        // Act
        var result = await _handshakeInitiator.InitiateHandshakeAsync(
            _aliceId,
            _aliceDeviceId,
            _bobId,
            relayEndpoint,
            TestRelayIdentityId,
            bobBundle,
            AppId.Chat,
            "Initial Hello"u8.ToArray());

        // Assert
        result.IsSuccess.Should().BeTrue();
        var session = result.Value!;
        session.OwnerIdentityId.Should().Be(_aliceId);
        session.RemotePeerId.Should().Be(_bobId);

        var savedSession = await _sessionRepo.GetActiveSessionAsync(_aliceId, _aliceDeviceId, _bobId, _bobDeviceId, TestRelayIdentityId);
        savedSession.Should().NotBeNull();

        _outboxRepo.AllJobs.Should().HaveCount(1);
        var job = _outboxRepo.AllJobs.First();
        job.OwnerIdentityId.Should().Be(_aliceId);
        job.RecipientIdentityId.Should().Be(_bobId);

        var registrations = await _deviceRegistrationStore.GetDeviceMapAsync(_bobId, relayEndpoint);
        registrations.Should().ContainKey(_bobDeviceId);
        registrations[_bobDeviceId].Should().Be(bobBundle.RegistrationId);
    }

    [Test]
    public async Task InitiateHandshakeAsync_ZeroRemoteDevice_ReturnsFailure()
    {
        var bobBundle = CreateBobPreKeyBundle(out _, out _, out var pqMaterial) with { DeviceId = default };
        pqMaterial.PrivateKey.Dispose();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value;

        var result = await _handshakeInitiator.InitiateHandshakeAsync(
            _aliceId,
            _aliceDeviceId,
            _bobId,
            relayEndpoint,
            PublicIdentityId.New(),
            bobBundle);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("INVALID_REMOTE_DEVICE_ID");
        (await _deviceRegistrationStore.GetDeviceMapAsync(_bobId, relayEndpoint)).Should().BeEmpty();
    }

    [Test]
    public async Task ReceiveInvitationAsync_WhenSenderBlocked_ReturnsFailure()
    {
        // Arrange
        var contact = new PeerContact(
            _bobId,
            _aliceId,
            ContactNickname.Create("Alice", _aliceId),
            PeerTrustLevel.Verified,
            _timeProvider.UtcNow,
            _aliceIdentityKey);
        contact.Block();
        await _contactRepo.SaveAsync(contact);

        var (_, ephPub) = _cryptoEngine.GenerateEphemeralKeyPair();
        var envelope = new InboundHandshakeEnvelope(
            RecipientIdentityId: _bobId,
            SenderIdentityId: _aliceId,
            SenderDeviceId: _aliceDeviceId,
            SenderIdentityKey: _aliceIdentityKey,
            SenderEphemeralKey: ephPub,
            SignedPreKeyId: 1,
            OneTimePreKeyId: null,
            PqPreKeyId: PqPreKeyId.First,
            PqKemCiphertext: PqTestKeys.DummyCiphertext(),
            EncryptedPayload: ReadOnlyMemory<byte>.Empty,
            ReceivedAtUtc: DateTimeOffset.UtcNow) { RelayIdentityId = TestRelayIdentityId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("CONTACT_BLOCKED");
    }

    [Test]
    public async Task ReceiveInvitationAsync_WhenEphemeralKeyReplayed_ReturnsFailure()
    {
        // Arrange
        var (_, ephPub) = _cryptoEngine.GenerateEphemeralKeyPair();
        var envelope = new InboundHandshakeEnvelope(
            RecipientIdentityId: _bobId,
            SenderIdentityId: _aliceId,
            SenderDeviceId: _aliceDeviceId,
            SenderIdentityKey: _aliceIdentityKey,
            SenderEphemeralKey: ephPub,
            SignedPreKeyId: 1,
            OneTimePreKeyId: null,
            PqPreKeyId: PqPreKeyId.First,
            PqKemCiphertext: PqTestKeys.DummyCiphertext(),
            EncryptedPayload: ReadOnlyMemory<byte>.Empty,
            ReceivedAtUtc: DateTimeOffset.UtcNow) { RelayIdentityId = TestRelayIdentityId };

        // First attempt succeeds (deferred to coordinator)
        var firstResult = await _handshakeResponder.ReceiveInvitationAsync(envelope);
        firstResult.IsSuccess.Should().BeTrue();

        // Second attempt with exact same ephemeral key is rejected by replay filter
        var replayResult = await _handshakeResponder.ReceiveInvitationAsync(envelope);
        replayResult.IsSuccess.Should().BeFalse();
        replayResult.Error!.Code.Should().Be("HANDSHAKE_REPLAY_DETECTED");
    }

    [Test]
    public async Task ReceiveInvitationAsync_WhenContactNotFound_DefersToCoordinator()
    {
        // Arrange (no contact exists)
        var (_, ephPub) = _cryptoEngine.GenerateEphemeralKeyPair();
        var envelope = new InboundHandshakeEnvelope(
            RecipientIdentityId: _bobId,
            SenderIdentityId: _aliceId,
            SenderDeviceId: _aliceDeviceId,
            SenderIdentityKey: _aliceIdentityKey,
            SenderEphemeralKey: ephPub,
            SignedPreKeyId: 1,
            OneTimePreKeyId: null,
            PqPreKeyId: PqPreKeyId.First,
            PqKemCiphertext: PqTestKeys.DummyCiphertext(),
            EncryptedPayload: ReadOnlyMemory<byte>.Empty,
            ReceivedAtUtc: DateTimeOffset.UtcNow) { RelayIdentityId = TestRelayIdentityId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var savedContact = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId);
        savedContact.Should().NotBeNull();
        savedContact!.State.Should().Be(ContactState.PendingApproval);

        // Session should NOT be created yet
        var session = await _sessionRepo.GetActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        session.Should().BeNull();
    }

    [Test]
    public async Task ReceiveInvitationAsync_WhenContactActive_DerivesSessionAndDispatchesMessage()
    {
        // Arrange
        var contact = new PeerContact(
            _bobId,
            _aliceId,
            ContactNickname.Create("Alice", _aliceId),
            PeerTrustLevel.Verified,
            _timeProvider.UtcNow,
            _aliceIdentityKey);
        await _contactRepo.SaveAsync(contact);

        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        // Alice initiates X3DH
        var x3dhInitResult = X3dhAgreement.Initiate(_alicePrivKey, _aliceIdentityKey, bobBundle, _cryptoEngine).Value!;

        // Alice derives outbound session and encrypts initial message
        var aliceSession = DirectRatchetSession.CreateFromX3dhInitiator(
            _aliceId,
            _aliceDeviceId,
            _bobId,
            _bobDeviceId,
            x3dhInitResult,
            bobBundle.SignedPreKey,
            bobBundle.IdentityKey,
            _cryptoEngine).Value!;

        var (counter, messageKey, _) = aliceSession.StepSendingChain(_cryptoEngine).Value;
        byte[] payloadData = "Piggybacked Hello"u8.ToArray();
        byte[] inner = new byte[1 + payloadData.Length];
        inner[0] = AppId.Chat.Value;
        Buffer.BlockCopy(payloadData, 0, inner, 1, payloadData.Length);

        byte[] initialCiphertext;
        using (messageKey)
        using (var expanded = messageKey.Expand(counter))
        {
            initialCiphertext = _cryptoEngine.EncryptAesGcm(expanded.CipherKey, expanded.Nonce, inner, BuildHandshakeAd(bobBundle.PqPreKeyPublic));
        }

        var envelope = new InboundHandshakeEnvelope(
            RecipientIdentityId: _bobId,
            SenderIdentityId: _aliceId,
            SenderDeviceId: _aliceDeviceId,
            SenderIdentityKey: _aliceIdentityKey,
            SenderEphemeralKey: x3dhInitResult.EphemeralPublicKey,
            SignedPreKeyId: 1,
            OneTimePreKeyId: 42,
            PqPreKeyId: bobBundle.PqPreKeyId,
            PqKemCiphertext: x3dhInitResult.PqKemCiphertext,
            EncryptedPayload: initialCiphertext,
            ReceivedAtUtc: DateTimeOffset.UtcNow) { RelayIdentityId = TestRelayIdentityId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeTrue();

        var bobSession = await _sessionRepo.GetActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        bobSession.Should().NotBeNull();

        chatHandler.HandledContexts.Should().HaveCount(1);
        chatHandler.CopiedPayloads[0].Should().BeEquivalentTo(payloadData);
    }

    [Test]
    public async Task ReceiveInvitationAsync_TrustedContactWithRelayEndpoint_CreatesRelayScopedActiveChannel()
    {
        // Arrange: Alice is already a trusted contact of Bob (e.g. paired over a first relay).
        // A second handshake arrives carrying relay provenance for a different exchange, as
        // threaded by MailboxDrainService from the drain target.
        var contact = new PeerContact(
            _bobId,
            _aliceId,
            ContactNickname.Create("Alice", _aliceId),
            PeerTrustLevel.Verified,
            _timeProvider.UtcNow,
            _aliceIdentityKey);
        await _contactRepo.SaveAsync(contact);

        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        var x3dhInitResult = X3dhAgreement.Initiate(_alicePrivKey, _aliceIdentityKey, bobBundle, _cryptoEngine).Value!;

        var aliceSession = DirectRatchetSession.CreateFromX3dhInitiator(
            _aliceId,
            _aliceDeviceId,
            _bobId,
            _bobDeviceId,
            x3dhInitResult,
            bobBundle.SignedPreKey,
            bobBundle.IdentityKey,
            _cryptoEngine).Value!;

        var (counter, messageKey, _) = aliceSession.StepSendingChain(_cryptoEngine).Value;
        byte[] payloadData = "second-relay hello"u8.ToArray();
        byte[] inner = new byte[1 + payloadData.Length];
        inner[0] = AppId.Chat.Value;
        Buffer.BlockCopy(payloadData, 0, inner, 1, payloadData.Length);

        byte[] initialCiphertext;
        using (messageKey)
        using (var expanded = messageKey.Expand(counter))
        {
            initialCiphertext = _cryptoEngine.EncryptAesGcm(expanded.CipherKey, expanded.Nonce, inner, BuildHandshakeAd(bobBundle.PqPreKeyPublic));
        }

        var relayEndpoint = RelayEndpoint.Create("percolator://relay2.example.test:9443").Value!;
        var expectedChannelId = ChannelId.DeterministicForDirect(_bobId, _aliceId, TestRelayIdentityId);

        var envelope = new InboundHandshakeEnvelope(
            RecipientIdentityId: _bobId,
            SenderIdentityId: _aliceId,
            SenderDeviceId: _aliceDeviceId,
            SenderIdentityKey: _aliceIdentityKey,
            SenderEphemeralKey: x3dhInitResult.EphemeralPublicKey,
            SignedPreKeyId: 1,
            OneTimePreKeyId: 42,
            PqPreKeyId: bobBundle.PqPreKeyId,
            PqKemCiphertext: x3dhInitResult.PqKemCiphertext,
            EncryptedPayload: initialCiphertext,
            ReceivedAtUtc: DateTimeOffset.UtcNow)
        { RelayEndpoint = relayEndpoint, RelayIdentityId = TestRelayIdentityId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert: the responder's per-exchange direct channel exists, is Active, carries the
        // relay endpoint, and the 0-RTT payload dispatch used the relay-scoped channel ID.
        result.IsSuccess.Should().BeTrue();

        var channel = await _channelRepo.GetDirectByIdAsync(expectedChannelId);
        channel.Should().NotBeNull("the completed X3DH handshake is cryptographic proof of the peer and must create the per-exchange responder channel");
        channel!.Status.Should().Be(DirectChannelStatus.Active);
        channel.RelayEndpoint.Should().Be(relayEndpoint);

        chatHandler.HandledContexts.Should().HaveCount(1);
        chatHandler.HandledContexts[0].ChannelId.Should().Be(expectedChannelId);
    }

    [Test]
    public async Task ReceiveInvitationAsync_WhenPendingApproval_PreservesEnvelopeAndCompletesUponApproval()
    {
        // Bob pre-keys setup
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        // Alice initiates X3DH
        var x3dhInitResult = X3dhAgreement.Initiate(_alicePrivKey, _aliceIdentityKey, bobBundle, _cryptoEngine).Value!;
        var aliceSession = DirectRatchetSession.CreateFromX3dhInitiator(
            _aliceId,
            _aliceDeviceId,
            _bobId,
            _bobDeviceId,
            x3dhInitResult,
            bobBundle.SignedPreKey,
            bobBundle.IdentityKey,
            _cryptoEngine).Value!;

        var (counter, messageKey, _) = aliceSession.StepSendingChain(_cryptoEngine).Value;
        byte[] payloadData = "Greeting while stranger"u8.ToArray();
        byte[] inner = new byte[1 + payloadData.Length];
        inner[0] = AppId.Chat.Value;
        Buffer.BlockCopy(payloadData, 0, inner, 1, payloadData.Length);

        byte[] initialCiphertext;
        using (messageKey)
        using (var expanded = messageKey.Expand(counter))
        {
            initialCiphertext = _cryptoEngine.EncryptAesGcm(expanded.CipherKey, expanded.Nonce, inner, BuildHandshakeAd(bobBundle.PqPreKeyPublic));
        }

        var envelope = new InboundHandshakeEnvelope(
            RecipientIdentityId: _bobId,
            SenderIdentityId: _aliceId,
            SenderDeviceId: _aliceDeviceId,
            SenderIdentityKey: _aliceIdentityKey,
            SenderEphemeralKey: x3dhInitResult.EphemeralPublicKey,
            SignedPreKeyId: 1,
            OneTimePreKeyId: 42,
            PqPreKeyId: bobBundle.PqPreKeyId,
            PqKemCiphertext: x3dhInitResult.PqKemCiphertext,
            EncryptedPayload: initialCiphertext,
            ReceivedAtUtc: DateTimeOffset.UtcNow) { RelayIdentityId = TestRelayIdentityId };

        // Act 1: Alice is stranger -> ReceiveInvitationAsync defers to PendingApproval
        var receiveResult = await _handshakeResponder.ReceiveInvitationAsync(envelope);
        receiveResult.IsSuccess.Should().BeTrue();

        // Contact is pending
        var contact = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId);
        contact.Should().NotBeNull();
        contact!.State.Should().Be(ContactState.PendingApproval);

        // Envelope is persisted in pending repository
        var pendingEnvelope = await _pendingHandshakeRepo.GetPendingHandshakeAsync(_bobId, _aliceId);
        pendingEnvelope.Should().NotBeNull();
        pendingEnvelope!.EncryptedPayload.ToArray().Should().BeEquivalentTo(initialCiphertext);

        // No session created yet, handler not invoked yet
        var sessionBefore = await _sessionRepo.GetActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        sessionBefore.Should().BeNull();
        chatHandler.HandledContexts.Should().BeEmpty();

        // Act 2: Bob approves the contact and completes the handshake
        var approveResult = await _coordinator.ApproveRequestAsync(_bobId, _aliceId);
        approveResult.IsSuccess.Should().BeTrue();

        var completeResult = await _handshakeResponder.CompletePendingHandshakeAsync(_bobId, _aliceId);

        // Assert 2
        completeResult.IsSuccess.Should().BeTrue();

        // Session is now created and saved
        var sessionAfter = await _sessionRepo.GetActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        sessionAfter.Should().NotBeNull();

        // App payload was decrypted and dispatched!
        chatHandler.HandledContexts.Should().HaveCount(1);
        chatHandler.CopiedPayloads[0].Should().BeEquivalentTo(payloadData);

        // Pending envelope is purged
        var pendingAfter = await _pendingHandshakeRepo.GetPendingHandshakeAsync(_bobId, _aliceId);
        pendingAfter.Should().BeNull();
    }

    /// <summary>
    /// Runs the initiator side of the handshake in-process: X3DH initiate, session
    /// creation, and AD-bound encryption of the piggybacked chat payload. Each call
    /// generates a fresh ephemeral key, so successive envelopes pass the replay filter.
    /// </summary>
    private InboundHandshakeEnvelope BuildAliceEnvelope(PreKeyBundle bobBundle, byte[] payloadData)
    {
        var x3dhInitResult = X3dhAgreement.Initiate(_alicePrivKey, _aliceIdentityKey, bobBundle, _cryptoEngine).Value!;
        var aliceSession = DirectRatchetSession.CreateFromX3dhInitiator(
            _aliceId,
            _aliceDeviceId,
            _bobId,
            _bobDeviceId,
            x3dhInitResult,
            bobBundle.SignedPreKey,
            bobBundle.IdentityKey,
            _cryptoEngine).Value!;

        var (counter, messageKey, _) = aliceSession.StepSendingChain(_cryptoEngine).Value;
        byte[] inner = new byte[1 + payloadData.Length];
        inner[0] = AppId.Chat.Value;
        Buffer.BlockCopy(payloadData, 0, inner, 1, payloadData.Length);

        byte[] initialCiphertext;
        using (messageKey)
        using (var expanded = messageKey.Expand(counter))
        {
            initialCiphertext = _cryptoEngine.EncryptAesGcm(
                expanded.CipherKey, expanded.Nonce, inner, BuildHandshakeAd(bobBundle.PqPreKeyPublic));
        }

        return new InboundHandshakeEnvelope(
            RecipientIdentityId: _bobId,
            SenderIdentityId: _aliceId,
            SenderDeviceId: _aliceDeviceId,
            SenderIdentityKey: _aliceIdentityKey,
            SenderEphemeralKey: x3dhInitResult.EphemeralPublicKey,
            SignedPreKeyId: 1,
            OneTimePreKeyId: 42,
            PqPreKeyId: bobBundle.PqPreKeyId,
            PqKemCiphertext: x3dhInitResult.PqKemCiphertext,
            EncryptedPayload: initialCiphertext,
            ReceivedAtUtc: DateTimeOffset.UtcNow) { RelayIdentityId = TestRelayIdentityId };
    }

    private async Task MakeAliceTrustedContactAsync()
    {
        var contact = new PeerContact(
            _bobId,
            _aliceId,
            ContactNickname.Create("Alice", _aliceId),
            PeerTrustLevel.Verified,
            _timeProvider.UtcNow,
            _aliceIdentityKey);
        await _contactRepo.SaveAsync(contact);
    }

    [Test]
    public async Task ReceiveInvitationAsync_PqOneTimePreKey_IsConsumedExactlyOnce()
    {
        // Arrange: trusted contact, real PQOPK in Bob's store
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        // Act 1: first handshake succeeds and consumes the PQOPK
        var first = await _handshakeResponder.ReceiveInvitationAsync(
            BuildAliceEnvelope(bobBundle, "first"u8.ToArray()));

        first.IsSuccess.Should().BeTrue();
        (await _preKeyStore.CountAvailablePqOneTimePreKeysAsync(_bobId, DeviceId.Primary))
            .Should().Be(0, "the PQOPK is atomically consumed by the first handshake");
        chatHandler.HandledContexts.Should().HaveCount(1);

        // Act 2: a second handshake referencing the same (consumed) PQ key id finds
        // neither the one-time key nor a last-resort key under that id.
        var second = await _handshakeResponder.ReceiveInvitationAsync(
            BuildAliceEnvelope(bobBundle, "second"u8.ToArray()));

        second.IsSuccess.Should().BeFalse();
        second.Error!.Code.Should().Be("PQ_PREKEY_MISSING");
        chatHandler.HandledContexts.Should().HaveCount(1, "the second payload is never dispatched");
    }

    [Test]
    public async Task ReceiveInvitationAsync_PqSignedPreKeyFallback_IsReusedWithoutConsumption()
    {
        // Arrange: trusted contact; the bundle's PQ key is the last-resort PQSPK,
        // stored as a signed generation rather than a one-time key. The store assigns
        // the generation id, so the bundle is rebuilt to reference it.
        await MakeAliceTrustedContactAsync();
        var templateBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await _preKeyStore.StoreSignedPreKeyAsync(_bobId, DeviceId.Primary, bobSpkPriv, templateBundle.SignedPreKey, templateBundle.SignedPreKeySignature);
        await _preKeyStore.StoreOneTimePreKeysAsync(_bobId, DeviceId.Primary, [new OneTimePreKeyMaterial(42, bobOpkPriv, templateBundle.OneTimePreKey!)]);
        var assignedPqId = await _preKeyStore.StorePqSignedPreKeyAsync(_bobId, DeviceId.Primary, pqMaterial.PrivateKey, pqMaterial.PublicKey, pqMaterial.Signature);
        pqMaterial.PrivateKey.Dispose();
        var bobBundle = templateBundle with { PqPreKeyId = assignedPqId };

        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        // Act: two successive handshakes both reference the PQSPK id
        var first = await _handshakeResponder.ReceiveInvitationAsync(
            BuildAliceEnvelope(bobBundle, "first"u8.ToArray()));
        var second = await _handshakeResponder.ReceiveInvitationAsync(
            BuildAliceEnvelope(bobBundle, "second"u8.ToArray()));

        // Assert: both succeed — the last-resort key is never consumed
        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        chatHandler.HandledContexts.Should().HaveCount(2);
        (await _preKeyStore.GetPqSignedPreKeyAsync(_bobId, DeviceId.Primary, bobBundle.PqPreKeyId))
            .Should().NotBeNull("the last-resort PQSPK is retained after use");
    }

    [Test]
    public async Task ReceiveInvitationAsync_WhenResponderPqKeyDiffersFromInitiator_AdMismatchRejectsDecryption()
    {
        // Arrange: the initiator encapsulated against (and bound AD to) the bundle's PQ
        // public key, but Bob's store holds a DIFFERENT PQ key under the same id — the
        // reconstructed responder AD mismatches and AEAD authentication must fail.
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        pqMaterial.PrivateKey.Dispose();

        await _preKeyStore.StoreSignedPreKeyAsync(_bobId, DeviceId.Primary, bobSpkPriv, bobBundle.SignedPreKey, bobBundle.SignedPreKeySignature);
        await _preKeyStore.StoreOneTimePreKeysAsync(_bobId, DeviceId.Primary, [new OneTimePreKeyMaterial(42, bobOpkPriv, bobBundle.OneTimePreKey!)]);

        var (wrongPqPriv, wrongPqPub) = _cryptoEngine.GeneratePqPreKeyPair();
        var wrongSig = DeviceLinkProof.FromBytes(_cryptoEngine.SignEd25519(_bobPrivKey, wrongPqPub.Span));
        await _preKeyStore.StorePqOneTimePreKeysAsync(_bobId, DeviceId.Primary,
            [new PqPreKeyMaterial(bobBundle.PqPreKeyId, wrongPqPriv, wrongPqPub, wrongSig)]);
        wrongPqPriv.Dispose();

        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(
            BuildAliceEnvelope(bobBundle, "tampered"u8.ToArray()));

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("HANDSHAKE_DECRYPT_FAILED");
        chatHandler.HandledContexts.Should().BeEmpty();
    }

    [Test]
    public async Task ReceiveInvitationAsync_NonContactGroupCoMember_BypassesQuarantineAndSavesSessionAndIdentityKey()
    {
        // Arrange: Alice and Bob are NOT 1:1 contacts, but share an active GroupChannel.
        var groupId = ChannelId.New();
        var endpoint = RelayEndpoint.Parse("percolator://relay.example.com");
        var group = Percolator.Domain.Channels.Model.GroupChannel.CreateGenesis(
            groupId,
            _bobId,
            "Co-Member Group",
            _timeProvider,
            endpoint,
            initialInvitees: new[] { _aliceId }).Value!;
        group.PromotePendingMember(_aliceId, _timeProvider).IsSuccess.Should().BeTrue();
        await _channelRepo.SaveGroupAsync(group);

        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await _preKeyStore.StoreSignedPreKeyAsync(_bobId, DeviceId.Primary, bobSpkPriv, bobBundle.SignedPreKey, bobBundle.SignedPreKeySignature);
        await _preKeyStore.StoreOneTimePreKeysAsync(_bobId, DeviceId.Primary, [new OneTimePreKeyMaterial(42, bobOpkPriv, bobBundle.OneTimePreKey!)]);
        await _preKeyStore.StorePqOneTimePreKeysAsync(_bobId, DeviceId.Primary, [pqMaterial]);

        var envelope = BuildAliceEnvelope(bobBundle, Array.Empty<byte>()) with { GroupChannelId = groupId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert: session established directly, no 1:1 contact-request quarantine, and Alice's IdentityKey persisted.
        result.IsSuccess.Should().BeTrue();
        (await _pendingHandshakeRepo.GetPendingHandshakeAsync(_bobId, _aliceId)).Should().BeNull();
        (await _sessionRepo.GetActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().NotBeNull();
        (await _deviceRegistrationStore.GetIdentityKeyAsync(_aliceId)).Should().Be(envelope.SenderIdentityKey);
    }

    [Test]
    public async Task ReceiveInvitationAsync_PendingGroupMember_PromotedDuringReconcile_BypassesQuarantine()
    {
        // Arrange: Alice is still PendingMembers in Bob's local snapshot — her accept
        // commit raced ahead of the last reconcile. The reconcile promotes her, so her
        // 0-RTT handshake must be processed, not quarantined.
        var groupId = ChannelId.New();
        var group = Percolator.Domain.Channels.Model.GroupChannel.CreateGenesis(
            groupId,
            _bobId,
            "Co-Member Group",
            _timeProvider,
            RelayEndpoint.Parse("percolator://relay.example.com"),
            initialInvitees: new[] { _aliceId }).Value!;
        await _channelRepo.SaveGroupAsync(group);

        _groupStateSynchronizer.OnReconcile = async (channelId, _) =>
        {
            var fetched = await _channelRepo.GetGroupByIdAsync(channelId);
            fetched!.PromotePendingMember(_aliceId, _timeProvider).IsSuccess.Should().BeTrue();
            await _channelRepo.SaveGroupAsync(fetched);
            return Percolator.Domain.Common.DomainResult.Success();
        };

        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var envelope = BuildAliceEnvelope(bobBundle, Array.Empty<byte>()) with { GroupChannelId = groupId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeTrue();
        _groupStateSynchronizer.CallCount.Should().Be(1);
        (await _pendingHandshakeRepo.GetPendingHandshakeAsync(_bobId, _aliceId))
            .Should().BeNull("a group member confirmed active by reconcile must not be quarantined");
        (await _sessionRepo.GetActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().NotBeNull();
    }

    [Test]
    public async Task ReceiveInvitationAsync_PendingGroupMember_NeverPromoted_StaysQuarantined()
    {
        // Arrange: Alice is pending locally and the reconcile confirms she is still not
        // active — the handshake is quarantined for the contact-approval path instead of
        // establishing a session.
        var groupId = ChannelId.New();
        var group = Percolator.Domain.Channels.Model.GroupChannel.CreateGenesis(
            groupId,
            _bobId,
            "Co-Member Group",
            _timeProvider,
            RelayEndpoint.Parse("percolator://relay.example.com"),
            initialInvitees: new[] { _aliceId }).Value!;
        await _channelRepo.SaveGroupAsync(group);

        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var envelope = BuildAliceEnvelope(bobBundle, Array.Empty<byte>()) with { GroupChannelId = groupId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeTrue();
        _groupStateSynchronizer.CallCount.Should().Be(1);
        (await _pendingHandshakeRepo.GetPendingHandshakeAsync(_bobId, _aliceId)).Should().NotBeNull();
        (await _sessionRepo.GetActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().BeNull();
    }

    [Test]
    public async Task ReceiveInvitationAsync_PendingOutboundContact_MatchingKey_ActivatesChannelAndContact()
    {
        // Arrange: Bob previously sent Alice an outbound contact request, pinning her
        // identity key (ContactState.PendingOutbound). Alice's 0-RTT PreKey reply arrives.
        var contact = PeerContact.CreateOutboundRequest(_bobId, _aliceId, _aliceIdentityKey, _timeProvider).Value!;
        await _contactRepo.SaveAsync(contact);

        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value!;
        var envelope = BuildAliceEnvelope(bobBundle, "mutual hello"u8.ToArray()) with { RelayEndpoint = relayEndpoint };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert: both the per-exchange channel and the outbound contact are activated.
        result.IsSuccess.Should().BeTrue();

        var channelId = ChannelId.DeterministicForDirect(_bobId, _aliceId, TestRelayIdentityId);
        var channel = await _channelRepo.GetDirectByIdAsync(channelId);
        channel.Should().NotBeNull();
        channel!.Status.Should().Be(DirectChannelStatus.Active);

        var updatedContact = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId);
        updatedContact.Should().NotBeNull();
        updatedContact!.State.Should().Be(ContactState.Active);

        chatHandler.HandledContexts.Should().HaveCount(1);
    }

    [Test]
    public async Task ReceiveInvitationAsync_PendingOutboundContact_MismatchedKey_FailsBeforeConsumingPreKeysOrActivating()
    {
        // Arrange: PendingOutbound contact pins Alice's genuine key, but the envelope
        // claims a different sender identity key.
        var contact = PeerContact.CreateOutboundRequest(_bobId, _aliceId, _aliceIdentityKey, _timeProvider).Value!;
        await _contactRepo.SaveAsync(contact);

        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        byte[] evilPub = new byte[32];
        evilPub[0] = 0xEE;
        var evilKey = IdentityKey.FromSpan(evilPub);
        var (_, ephPub) = _cryptoEngine.GenerateEphemeralKeyPair();
        var envelope = new InboundHandshakeEnvelope(
            RecipientIdentityId: _bobId,
            SenderIdentityId: _aliceId,
            SenderDeviceId: _aliceDeviceId,
            SenderIdentityKey: evilKey,
            SenderEphemeralKey: ephPub,
            SignedPreKeyId: 1,
            OneTimePreKeyId: 42,
            PqPreKeyId: bobBundle.PqPreKeyId,
            PqKemCiphertext: PqTestKeys.DummyCiphertext(),
            EncryptedPayload: ReadOnlyMemory<byte>.Empty,
            ReceivedAtUtc: DateTimeOffset.UtcNow) { RelayIdentityId = TestRelayIdentityId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert: fail-closed before consuming any OPK/PQOPK, creating a session, or activating the contact.
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("IDENTITY_KEY_MISMATCH");

        (await _preKeyStore.CountAvailablePqOneTimePreKeysAsync(_bobId, DeviceId.Primary))
            .Should().Be(1, "the mismatch is rejected before any PQ pre-key is consumed");
        (await _sessionRepo.GetActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().BeNull();

        var updatedContact = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId);
        updatedContact!.State.Should().Be(ContactState.PendingOutbound);
    }

    private sealed class NoOpGroupStateSynchronizer : Percolator.Application.Ports.IGroupStateSynchronizer
    {
        public Func<ChannelId, PublicIdentityId, ValueTask<Percolator.Domain.Common.DomainResult>>? OnReconcile { get; set; }
        public int CallCount { get; private set; }

        public ValueTask<Percolator.Domain.Common.DomainResult> ReconcileFromRelayAsync(
            ChannelId channelId,
            PublicIdentityId localOwnerId,
            CancellationToken ct = default)
        {
            CallCount++;
            return OnReconcile?.Invoke(channelId, localOwnerId)
                ?? ValueTask.FromResult(Percolator.Domain.Common.DomainResult.Success());
        }
    }
}

