using Percolator.Application.Connections.Events;
using Percolator.Application.Delivery;
using Percolator.Application.Egress;
using Percolator.Application.Handshake;
using Percolator.Application.Services;
using Percolator.Application.Ingress;
using Percolator.Application.Ports;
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
    private InMemoryPeerIdentityKeyPinStore _identityKeyPinStore = null!;
    private FakeLocalDeviceContext _localDeviceContext = null!;
    private NoOpGroupStateSynchronizer _groupStateSynchronizer = null!;
    private FakePayloadSender _payloadSender = null!;
    private FakeInitialHandshakePayloadProvider _initialPayloadProvider = null!;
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
        _identityKeyPinStore = new InMemoryPeerIdentityKeyPinStore();
        _groupStateSynchronizer = new NoOpGroupStateSynchronizer();
        _payloadSender = new FakePayloadSender();
        _initialPayloadProvider = new FakeInitialHandshakePayloadProvider();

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
            new Percolator.Application.Services.KeyedSemaphoreLockService(),
            new FakeRelayDirectory(),
            _identityKeyPinStore);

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
            _identityKeyPinStore,
            _eventPublisher,
            new NoOpChannelLockService(),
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
            _identityKeyPinStore,
            new Percolator.Application.Services.KeyedSemaphoreLockService(),
            _wirePacker,
            _payloadSender,
            _initialPayloadProvider,
            new ShareBackRateLimiter(_timeProvider),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<HandshakeResponder>.Instance);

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

    private PreKeyBundle CreateBobPreKeyBundle(
        out EphemeralPrivateKey bobSpkPriv,
        out EphemeralPrivateKey bobOpkPriv,
        out PqPreKeyMaterial bobPqMaterial,
        uint oneTimePreKeyId = 42,
        uint pqPreKeyId = 7)
    {
        var spkPair = _cryptoEngine.GenerateEphemeralKeyPair();
        bobSpkPriv = spkPair.PrivateKey;

        var opkPair = _cryptoEngine.GenerateEphemeralKeyPair();
        bobOpkPriv = opkPair.PrivateKey;

        var spkSig = _cryptoEngine.SignEd25519(_bobPrivKey, spkPair.PublicKey.Span);

        var (pqPriv, pqPub) = _cryptoEngine.GeneratePqPreKeyPair();
        var pqSig = DeviceLinkProof.FromBytes(_cryptoEngine.SignEd25519(_bobPrivKey, pqPub.Span));
        bobPqMaterial = new PqPreKeyMaterial(new PqPreKeyId(pqPreKeyId), pqPriv, pqPub, pqSig);

        return new PreKeyBundle(
            _bobDeviceId,
            RegistrationId.GenerateRandom(),
            _bobIdentityKey,
            spkPair.PublicKey,
            DeviceLinkProof.FromBytes(spkSig),
            SignedPreKeyId.First,
            new PqPreKeyId(pqPreKeyId),
            pqPub,
            pqSig,
            OneTimePreKeyId: oneTimePreKeyId,
            OneTimePreKey: opkPair.PublicKey);
    }

    private PreKeyBundle CreateAlicePreKeyBundle()
    {
        var spkPair = _cryptoEngine.GenerateEphemeralKeyPair();
        var opkPair = _cryptoEngine.GenerateEphemeralKeyPair();
        var (pqPriv, pqPub) = _cryptoEngine.GeneratePqPreKeyPair();
        using (spkPair.PrivateKey)
        using (opkPair.PrivateKey)
        using (pqPriv)
        {
            var spkSig = _cryptoEngine.SignEd25519(_alicePrivKey, spkPair.PublicKey.Span);
            var pqSig = DeviceLinkProof.FromBytes(_cryptoEngine.SignEd25519(_alicePrivKey, pqPub.Span));

            return new PreKeyBundle(
                _aliceDeviceId,
                RegistrationId.GenerateRandom(),
                _aliceIdentityKey,
                spkPair.PublicKey,
                DeviceLinkProof.FromBytes(spkSig),
                SignedPreKeyId.First,
                new PqPreKeyId(7),
                pqPub,
                pqSig,
                OneTimePreKeyId: 42,
                OneTimePreKey: opkPair.PublicKey);
        }
    }

    /// <summary>Stores the bundle's ECC and PQ one-time pre-keys in Bob's local store.</summary>
    private async Task StoreBobPreKeysAsync(
        PreKeyBundle bobBundle,
        EphemeralPrivateKey bobSpkPriv,
        EphemeralPrivateKey bobOpkPriv,
        PqPreKeyMaterial bobPqMaterial)
    {
        await _preKeyStore.StoreSignedPreKeyAsync(_bobId, DeviceId.Primary, bobSpkPriv, bobBundle.SignedPreKey, bobBundle.SignedPreKeySignature);
        await _preKeyStore.StoreOneTimePreKeysAsync(_bobId, DeviceId.Primary, [new OneTimePreKeyMaterial(bobBundle.OneTimePreKeyId, bobOpkPriv, bobBundle.OneTimePreKey!)]);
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

        var savedSession = await _sessionRepo.HasActiveSessionAsync(_aliceId, _aliceDeviceId, _bobId, _bobDeviceId, TestRelayIdentityId);
        savedSession.Should().BeTrue();

        _outboxRepo.AllJobs.Should().HaveCount(1);
        var job = _outboxRepo.AllJobs.First();
        job.OwnerIdentityId.Should().Be(_aliceId);
        job.RecipientIdentityId.Should().Be(_bobId);

        var registrations = await _deviceRegistrationStore.GetDeviceMapAsync(_aliceId, _bobId, TestRelayIdentityId);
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
        (await _deviceRegistrationStore.GetDeviceMapAsync(_aliceId, _bobId, TestRelayIdentityId)).Should().BeEmpty();
    }

    [Test]
    public async Task InitiateHandshakeAsync_WithoutGreeting_StillAttachesVerifiableInnerPayload()
    {
        var bobBundle = CreateBobPreKeyBundle(out _, out _, out var pqMaterial);
        pqMaterial.PrivateKey.Dispose();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value;

        var result = await _handshakeInitiator.InitiateHandshakeAsync(
            _aliceId, _aliceDeviceId, _bobId, relayEndpoint, TestRelayIdentityId, bobBundle);

        result.IsSuccess.Should().BeTrue();
        var wire = _outboxRepo.AllJobs.Single().Payload;
        var outer = _wirePacker.UnpackHandshakeMessage(
            _bobId, _aliceId, _aliceDeviceId, wire, _timeProvider.UtcNow).Value!;
        outer.EncryptedPayload.Length.Should().BeGreaterThan(0,
            "a greeting-less initiation must still carry an AEAD-verifiable inner payload");
        var pairwiseChannelId = ChannelId.DeterministicForDirect(_aliceId, _bobId, TestRelayIdentityId);
        _wirePacker.UnpackDirectRatchetMessage(
                pairwiseChannelId, _bobId, _aliceId, _aliceDeviceId,
                outer.EncryptedPayload, _timeProvider.UtcNow)
            .IsSuccess.Should().BeTrue("the inner payload is a packed DirectRatchetMessage");
    }

    [Test]
    public async Task ReceiveInvitationAsync_EmptyPayloadFreshInitiation_RejectedBeforeConsumingPreKeys()
    {
        await MakeAliceTrustedContactAsync();

        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        // A forged greeting-less envelope: X3DH alone proves no eph_priv possession, so
        // a fresh initiation without an inner payload must fail closed.
        var envelope = BuildAliceEnvelope(bobBundle, "ignored"u8.ToArray()) with
        {
            EncryptedPayload = ReadOnlyMemory<byte>.Empty
        };

        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("HANDSHAKE_PAYLOAD_REQUIRED");
        (await _preKeyStore.CountAvailableOneTimePreKeysAsync(_bobId, DeviceId.Primary)).Should().Be(1);
        (await _preKeyStore.CountAvailablePqOneTimePreKeysAsync(_bobId, DeviceId.Primary)).Should().Be(1);
        (await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId))
            .Should().BeFalse("no session may be committed for an unverifiable invitation");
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
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SenderRegistrationId: new RegistrationId(1u)) { RelayIdentityId = TestRelayIdentityId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("CONTACT_BLOCKED");
    }

    [Test]
    public async Task ReceiveInvitationAsync_WhenEphemeralKeyReplayed_QuarantineSaveIsIdempotent()
    {
        // Arrange — no contact exists, so the envelope defers to the coordinator. The
        // replay filter only runs on the fresh-initiation path; a retransmitted
        // stranger invite re-hits the idempotent quarantine save.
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
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SenderRegistrationId: new RegistrationId(1u)) { RelayIdentityId = TestRelayIdentityId };

        // First attempt succeeds (deferred to coordinator)
        var firstResult = await _handshakeResponder.ReceiveInvitationAsync(envelope);
        firstResult.IsSuccess.Should().BeTrue();

        // Second attempt with exact same envelope succeeds idempotently — no session,
        // no second contact.
        var replayResult = await _handshakeResponder.ReceiveInvitationAsync(envelope);
        replayResult.IsSuccess.Should().BeTrue();
        var contacts = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId);
        contacts.Should().NotBeNull();
        contacts!.State.Should().Be(ContactState.PendingApproval);
        (await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId))
            .Should().BeFalse();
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
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SenderRegistrationId: new RegistrationId(1u)) { RelayIdentityId = TestRelayIdentityId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var savedContact = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId);
        savedContact.Should().NotBeNull();
        savedContact!.State.Should().Be(ContactState.PendingApproval);

        // Session should NOT be created yet
        var session = await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        session.Should().BeFalse();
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

        var (counter, messageKey, localEphemeralKey) = aliceSession.StepSendingChain(_cryptoEngine).Value;
        var ratchetHeader = new RatchetHeader(localEphemeralKey ?? aliceSession.LocalEphemeralPublicKey!, counter, aliceSession.PreviousSendingChainLength);
        byte[] payloadData = "Piggybacked Hello"u8.ToArray();
        byte[] inner = new byte[1 + payloadData.Length];
        inner[0] = AppId.Chat.Value;
        Buffer.BlockCopy(payloadData, 0, inner, 1, payloadData.Length);

        byte[] initialCiphertext;
        using (messageKey)
        using (var expanded = messageKey.Expand(counter))
        {
            var aeadCiphertext = _cryptoEngine.EncryptAesGcm(expanded.CipherKey, expanded.Nonce, inner, DirectRatchetSession.BuildCanonicalAssociatedData(_aliceIdentityKey, _bobIdentityKey, ratchetHeader));
            initialCiphertext = _wirePacker.PackDirectRatchetMessage(ratchetHeader, aeadCiphertext).ToArray();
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
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SenderRegistrationId: new RegistrationId(1u)) { RelayIdentityId = TestRelayIdentityId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeTrue();

        var bobSession = await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        bobSession.Should().BeTrue();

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

        var (counter, messageKey, localEphemeralKey) = aliceSession.StepSendingChain(_cryptoEngine).Value;
        var ratchetHeader = new RatchetHeader(localEphemeralKey ?? aliceSession.LocalEphemeralPublicKey!, counter, aliceSession.PreviousSendingChainLength);
        byte[] payloadData = "second-relay hello"u8.ToArray();
        byte[] inner = new byte[1 + payloadData.Length];
        inner[0] = AppId.Chat.Value;
        Buffer.BlockCopy(payloadData, 0, inner, 1, payloadData.Length);

        byte[] initialCiphertext;
        using (messageKey)
        using (var expanded = messageKey.Expand(counter))
        {
            var aeadCiphertext = _cryptoEngine.EncryptAesGcm(expanded.CipherKey, expanded.Nonce, inner, DirectRatchetSession.BuildCanonicalAssociatedData(_aliceIdentityKey, _bobIdentityKey, ratchetHeader));
            initialCiphertext = _wirePacker.PackDirectRatchetMessage(ratchetHeader, aeadCiphertext).ToArray();
        }

        var relayEndpoint = RelayEndpoint.Create("percolator://relay2.example.test:5145").Value!;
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
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SenderRegistrationId: new RegistrationId(1u))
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

        var (counter, messageKey, localEphemeralKey) = aliceSession.StepSendingChain(_cryptoEngine).Value;
        var ratchetHeader = new RatchetHeader(localEphemeralKey ?? aliceSession.LocalEphemeralPublicKey!, counter, aliceSession.PreviousSendingChainLength);
        byte[] payloadData = "Greeting while stranger"u8.ToArray();
        byte[] inner = new byte[1 + payloadData.Length];
        inner[0] = AppId.Chat.Value;
        Buffer.BlockCopy(payloadData, 0, inner, 1, payloadData.Length);

        byte[] initialCiphertext;
        using (messageKey)
        using (var expanded = messageKey.Expand(counter))
        {
            var aeadCiphertext = _cryptoEngine.EncryptAesGcm(expanded.CipherKey, expanded.Nonce, inner, DirectRatchetSession.BuildCanonicalAssociatedData(_aliceIdentityKey, _bobIdentityKey, ratchetHeader));
            initialCiphertext = _wirePacker.PackDirectRatchetMessage(ratchetHeader, aeadCiphertext).ToArray();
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
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SenderRegistrationId: new RegistrationId(1u)) { RelayIdentityId = TestRelayIdentityId };

        // Act 1: Alice is stranger -> ReceiveInvitationAsync defers to PendingApproval
        var receiveResult = await _handshakeResponder.ReceiveInvitationAsync(envelope);
        receiveResult.IsSuccess.Should().BeTrue();

        // Contact is pending
        var contact = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId);
        contact.Should().NotBeNull();
        contact!.State.Should().Be(ContactState.PendingApproval);

        // Envelope is persisted in pending repository
        var pendingEnvelopes = await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId);
        pendingEnvelopes.Should().ContainSingle();
        pendingEnvelopes[0].EncryptedPayload.ToArray().Should().BeEquivalentTo(initialCiphertext);

        // No session created yet, handler not invoked yet
        var sessionBefore = await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        sessionBefore.Should().BeFalse();
        chatHandler.HandledContexts.Should().BeEmpty();

        // Act 2: Bob approves the contact and completes the handshake
        var approveResult = await _coordinator.ApproveRequestAsync(_bobId, _aliceId);
        approveResult.IsSuccess.Should().BeTrue();

        var completeResult = await _handshakeResponder.CompletePendingHandshakeAsync(_bobId, _aliceId);

        // Assert 2
        completeResult.IsSuccess.Should().BeTrue();

        // Session is now created and saved
        var sessionAfter = await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        sessionAfter.Should().BeTrue();

        // App payload was decrypted and dispatched!
        chatHandler.HandledContexts.Should().HaveCount(1);
        chatHandler.CopiedPayloads[0].Should().BeEquivalentTo(payloadData);

        // Pending envelope is purged
        var pendingAfter = await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId);
        pendingAfter.Should().BeEmpty();
    }

    [Test]
    public async Task CompletePendingHandshakeAsync_MultiDeviceStranger_CompletesAllQuarantinedEnvelopes()
    {
        // Arrange: the same unapproved sender (Alice) quarantines handshakes from two
        // distinct devices. Each initiation needs its own PQ one-time pre-key — a PQOPK
        // is single-use — and an OPK-less X3DH must not claim OneTimePreKeyId.
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var (pqPriv2, pqPub2) = _cryptoEngine.GeneratePqPreKeyPair();
        var pqSig2 = DeviceLinkProof.FromBytes(_cryptoEngine.SignEd25519(_bobPrivKey, pqPub2.Span));
        await _preKeyStore.StorePqOneTimePreKeysAsync(_bobId, DeviceId.Primary,
            [new PqPreKeyMaterial(new PqPreKeyId(8), pqPriv2, pqPub2, pqSig2)]);
        pqPriv2.Dispose();

        var device1Bundle = bobBundle with { OneTimePreKey = null, OneTimePreKeyId = 0 };
        var device2Bundle = device1Bundle with
        {
            PqPreKeyId = new PqPreKeyId(8),
            PqPreKeyPublic = pqPub2,
            PqPreKeySignature = pqSig2,
        };
        var device2 = new DeviceId(2);

        var first = await _handshakeResponder.ReceiveInvitationAsync(
            BuildAliceEnvelope(device1Bundle, "d1"u8.ToArray(), oneTimePreKeyId: null));
        var second = await _handshakeResponder.ReceiveInvitationAsync(
            BuildAliceEnvelope(device2Bundle, "d2"u8.ToArray(), oneTimePreKeyId: null)
                with { SenderDeviceId = device2 });

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        (await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId))
            .Should().HaveCount(2, "device 1 and device 2 quarantine under distinct PKs");

        // Act: approving the contact completes every quarantined envelope, not just one.
        var approveResult = await _coordinator.ApproveRequestAsync(_bobId, _aliceId);
        approveResult.IsSuccess.Should().BeTrue();
        var completeResult = await _handshakeResponder.CompletePendingHandshakeAsync(_bobId, _aliceId);

        completeResult.IsSuccess.Should().BeTrue();
        (await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId)).Should().BeEmpty();
        (await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId))
            .Should().BeTrue();
        (await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, device2, TestRelayIdentityId))
            .Should().BeTrue();
        _payloadSender.SentPayloads.Should().BeEmpty(
            "pending-completion processing never share-backs — the approval ceremony owns that share-back");
    }

    [Test]
    public async Task CompletePendingHandshakeAsync_PinMismatch_RotatesPinAndFlagsApproval()
    {
        // A stranger invite quarantines carrying Alice's key X.
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);
        var envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray());
        (await _handshakeResponder.ReceiveInvitationAsync(envelope)).IsSuccess.Should().BeTrue();

        // Before approval, a different key Y gets pinned for Alice — e.g. via a group
        // co-member invite processed while the 1:1 envelope sat in quarantine.
        var otherKey = IdentityKey.FromSpan(new byte[32].Select((_, i) => i == 0 ? (byte)0x77 : (byte)0).ToArray());
        (await _identityKeyPinStore.VerifyOrPinAsync(_bobId, _aliceId, otherKey, _timeProvider.UtcNow))
            .Should().Be(IdentityPinOutcome.PinnedFirstUse);

        // Approval + completion: inbound key observations follow Signal's Receiving
        // direction — the pin rotates to the AEAD-verified envelope key, the handshake
        // completes, and the peer is flagged unverified pending user review.
        var approveResult = await _coordinator.ApproveRequestAsync(_bobId, _aliceId);
        approveResult.IsSuccess.Should().BeTrue();
        var result = await _handshakeResponder.CompletePendingHandshakeAsync(_bobId, _aliceId);

        result.IsSuccess.Should().BeTrue();
        (await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId))
            .Should().BeTrue("a rotated inbound key must not brick messaging");

        var record = await _identityKeyPinStore.GetPinRecordAsync(_bobId, _aliceId);
        record.Should().NotBeNull();
        record!.IdentityPublicKey.Should().Be(_aliceIdentityKey,
            "the pin rotates to the AEAD-verified envelope key");
        record.VerificationStatus.Should().Be(IdentityVerificationStatus.Unverified);
        record.NeedsApproval.Should().BeTrue();
        _eventPublisher.PublishedEvents.OfType<PeerIdentityKeyChangedEvent>()
            .Should().ContainSingle(e => e.OwnerIdentityId == _bobId && e.PeerId == _aliceId,
                "the rotation must surface to safety-number UI");
        (await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId))
            .Should().BeEmpty();
    }

    /// <summary>
    /// Runs the initiator side of the handshake in-process: X3DH initiate, session
    /// creation, and AD-bound encryption of the piggybacked chat payload. Each call
    /// generates a fresh ephemeral key, so successive envelopes pass the replay filter.
    /// </summary>
    private InboundHandshakeEnvelope BuildAliceEnvelope(PreKeyBundle bobBundle, byte[] payloadData, uint? oneTimePreKeyId = 42, AppId? appId = null)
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

        var (counter, messageKey, localEphemeralKey) = aliceSession.StepSendingChain(_cryptoEngine).Value;
        var ratchetHeader = new RatchetHeader(localEphemeralKey ?? aliceSession.LocalEphemeralPublicKey!, counter, aliceSession.PreviousSendingChainLength);
        byte[] inner = new byte[1 + payloadData.Length];
        inner[0] = (appId ?? AppId.Chat).Value;
        Buffer.BlockCopy(payloadData, 0, inner, 1, payloadData.Length);

        byte[] initialCiphertext;
        using (messageKey)
        using (var expanded = messageKey.Expand(counter))
        {
            var aeadCiphertext = _cryptoEngine.EncryptAesGcm(
                expanded.CipherKey, expanded.Nonce, inner,
                DirectRatchetSession.BuildCanonicalAssociatedData(_aliceIdentityKey, _bobIdentityKey, ratchetHeader));
            initialCiphertext = _wirePacker.PackDirectRatchetMessage(ratchetHeader, aeadCiphertext).ToArray();
        }

        return new InboundHandshakeEnvelope(
            RecipientIdentityId: _bobId,
            SenderIdentityId: _aliceId,
            SenderDeviceId: _aliceDeviceId,
            SenderIdentityKey: _aliceIdentityKey,
            SenderEphemeralKey: x3dhInitResult.EphemeralPublicKey,
            SignedPreKeyId: 1,
            OneTimePreKeyId: oneTimePreKeyId,
            PqPreKeyId: bobBundle.PqPreKeyId,
            PqKemCiphertext: x3dhInitResult.PqKemCiphertext,
            EncryptedPayload: initialCiphertext,
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SenderRegistrationId: new RegistrationId(1u)) { RelayIdentityId = TestRelayIdentityId };
    }

    [Test]
    public async Task ReceiveInvitationAsync_FreshPeerInitiationFromActiveContact_SendsShareBack()
    {
        // Arrange: approved contact, fresh PreKey initiation (Case 2 commit, placement Active).
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        var envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray());

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert: the responder share-back went out on the pairwise channel.
        result.IsSuccess.Should().BeTrue();
        var pairwiseChannelId = ChannelId.DeterministicForDirect(_bobId, _aliceId, TestRelayIdentityId);
        _payloadSender.SentPayloads.Should().ContainSingle(ctx =>
            ctx.SenderIdentityId == _bobId &&
            ctx.RecipientIdentityId == _aliceId &&
            ctx.RecipientDeviceId == _aliceDeviceId &&
            ctx.ChannelId == pairwiseChannelId &&
            ctx.AppId == AppId.Chat &&
            ctx.Route == Percolator.PluginSdk.DeliveryRoute.RelayedOneToOne);
    }

    [Test]
    public async Task ReceiveInvitationAsync_RetransmittedInitiation_DoesNotSendShareBackTwice()
    {
        // Arrange
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);
        _appRouter.RegisterHandler(new FakeAppPayloadHandler(AppId.Chat));

        var envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray());

        // Act: same envelope retransmitted — matched InitiatorBaseKey takes Case 1.
        await _handshakeResponder.ReceiveInvitationAsync(envelope);
        await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert: exactly one share-back total — retransmissions produce no duplicate.
        _payloadSender.SentPayloads.Should().HaveCount(1);
    }

    [Test]
    public async Task ReceiveInvitationAsync_SecondFreshInitiationWithinCooldown_ReplacesSessionAndSuppressesShareBack()
    {
        // Arrange
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);
        _appRouter.RegisterHandler(new FakeAppPayloadHandler(AppId.Chat));

        var envelope1 = BuildAliceEnvelope(bobBundle, "first"u8.ToArray());
        // Second fresh initiation: fresh one-time pre-keys (the first handshake consumed OPK 42 / PQ key 7).
        var bobBundle2 = CreateBobPreKeyBundle(out var bobSpkPriv2, out var bobOpkPriv2, out var pqMaterial2,
            oneTimePreKeyId: 43, pqPreKeyId: 8);
        await StoreBobPreKeysAsync(bobBundle2, bobSpkPriv2, bobOpkPriv2, pqMaterial2);
        var envelope2 = BuildAliceEnvelope(bobBundle2, "second"u8.ToArray(), oneTimePreKeyId: 43);

        // Act
        var result1 = await _handshakeResponder.ReceiveInvitationAsync(envelope1);
        var result2 = await _handshakeResponder.ReceiveInvitationAsync(envelope2);

        // Assert: session is replaced, but the per-peer share-back cooldown suppresses a second send.
        result1.IsSuccess.Should().BeTrue();
        result2.IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().HaveCount(1);
        var record = await _sessionRepo.GetRecordAsync(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        record!.ActiveSession.Should().NotBeNull();
        record.ArchivedSessions.Should().HaveCount(1);
    }

    [Test]
    public async Task ReceiveInvitationAsync_FreshInitiationAfterCooldown_SendsShareBackAgain()
    {
        // Arrange
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);
        _appRouter.RegisterHandler(new FakeAppPayloadHandler(AppId.Chat));

        var envelope1 = BuildAliceEnvelope(bobBundle, "first"u8.ToArray());
        var bobBundle2 = CreateBobPreKeyBundle(out var bobSpkPriv2, out var bobOpkPriv2, out var pqMaterial2,
            oneTimePreKeyId: 43, pqPreKeyId: 8);
        await StoreBobPreKeysAsync(bobBundle2, bobSpkPriv2, bobOpkPriv2, pqMaterial2);
        var envelope2 = BuildAliceEnvelope(bobBundle2, "second"u8.ToArray(), oneTimePreKeyId: 43);

        // Act: cooldown expires between the two fresh initiations.
        await _handshakeResponder.ReceiveInvitationAsync(envelope1);
        _timeProvider.UtcNow += ShareBackRateLimiter.ShareBackTtl + TimeSpan.FromSeconds(1);
        var result2 = await _handshakeResponder.ReceiveInvitationAsync(envelope2);

        // Assert
        result2.IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().HaveCount(2);
    }

    [Test]
    public async Task ReceiveInvitationAsync_SessionGreetingInitiation_DoesNotShareBack()
    {
        // Arrange: a healing re-initiation carries SessionGreeting, not a real greeting
        // payload — share-backing it would be a silent liveness oracle.
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);
        var envelope = BuildAliceEnvelope(bobBundle, Array.Empty<byte>(), appId: AppId.SessionGreeting);

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert: session commits, no share-back emitted.
        result.IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().BeEmpty();
        (await _sessionRepo.HasActiveSessionAsync(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().BeTrue();
    }

    [Test]
    public async Task ReceiveInvitationAsync_SimultaneousInitiationTieBreakLoss_ArchivesAndSuppressesShareBack()
    {
        // Arrange: Bob's own unacknowledged initiation (LocalNew) occupies the active
        // slot; Alice's simultaneous initiation that loses the InitiatorBaseKey
        // tie-break commits Archived and must not emit a redundant share-back.
        // ApplicationTestCryptoEngine derives ephemeral keys from a monotonic counter,
        // so building Alice's envelope before Bob's X3DH init guarantees her
        // SenderEphemeralKey is lexicographically smaller (loses the tie-break).
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);
        _appRouter.RegisterHandler(new FakeAppPayloadHandler(AppId.Chat));
        var envelope = BuildAliceEnvelope(bobBundle, "alice hello"u8.ToArray());

        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value;
        var initiate = await _handshakeInitiator.InitiateHandshakeAsync(
            _bobId,
            _bobDeviceId,
            _aliceId,
            relayEndpoint,
            TestRelayIdentityId,
            CreateAlicePreKeyBundle(),
            AppId.Chat,
            "bob hello"u8.ToArray());
        initiate.IsSuccess.Should().BeTrue();

        var recordBefore = await _sessionRepo.GetRecordAsync(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        var bobInitiatorBaseKey = recordBefore!.ActiveSession!.InitiatorBaseKey;
        envelope.SenderEphemeralKey.Span.SequenceCompareTo(bobInitiatorBaseKey.Span)
            .Should().BeLessThanOrEqualTo(0, "Alice's initiation must lose the tie-break to land Archived");

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert: session archived, Bob's in-flight initiation still active, no share-back.
        result.IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().BeEmpty();
        var record = await _sessionRepo.GetRecordAsync(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        record!.ActiveSession!.InitiatorBaseKey.Span.SequenceEqual(bobInitiatorBaseKey.Span).Should().BeTrue();
        record.ArchivedSessions.Should().HaveCount(1);
    }

    [Test]
    public async Task ReceiveInvitationAsync_UnknownSender_NoShareBack()
    {
        // Arrange: no contact — quarantine path.
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);
        var envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray());

        // Act
        await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert
        _payloadSender.SentPayloads.Should().BeEmpty();
        (await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId)).Should().NotBeEmpty();
    }

    [Test]
    public async Task ReceiveInvitationAsync_RejectedContact_QuarantinesAndDoesNotShareBack()
    {
        // Arrange: previously rejected (not blocked) contact — consent must restage.
        await MakeAliceTrustedContactAsync();
        var contact = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId);
        contact!.Reject(block: false, _timeProvider).IsSuccess.Should().BeTrue();
        await _contactRepo.SaveAsync(contact);

        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);
        var envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray());

        // Act
        await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert: staged + reopened for approval, never silently re-accepted, no share-back.
        _payloadSender.SentPayloads.Should().BeEmpty();
        (await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId)).Should().NotBeEmpty();
        (await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId))!.State
            .Should().Be(ContactState.PendingApproval);
    }

    [Test]
    public async Task ReceiveInvitationAsync_ShareBackSendFailure_StillReturnsSuccess()
    {
        // Arrange
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);
        _appRouter.RegisterHandler(new FakeAppPayloadHandler(AppId.Chat));
        _payloadSender.ResultToReturn = Percolator.Domain.Common.DomainResult.Failure(
            new Percolator.Domain.Common.DomainError("SEND_FAILED", "boom"));

        var envelope = BuildAliceEnvelope(bobBundle, "hi"u8.ToArray());

        // Act + Assert: share-back failure is non-fatal — session still installs.
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);
        result.IsSuccess.Should().BeTrue();
        (await _sessionRepo.HasActiveSessionAsync(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().BeTrue();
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

        // Act: two successive handshakes both reference the PQSPK id — the second is an
        // OPK-less initiation (exhausted pool), since the first handshake consumed OPK 42.
        var first = await _handshakeResponder.ReceiveInvitationAsync(
            BuildAliceEnvelope(bobBundle, "first"u8.ToArray()));
        var second = await _handshakeResponder.ReceiveInvitationAsync(
            BuildAliceEnvelope(bobBundle with { OneTimePreKey = null }, "second"u8.ToArray(), oneTimePreKeyId: null));

        // Assert: both succeed — the last-resort key is never consumed
        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        chatHandler.HandledContexts.Should().HaveCount(2);
        (await _preKeyStore.GetPqSignedPreKeyAsync(_bobId, DeviceId.Primary, bobBundle.PqPreKeyId))
            .Should().NotBeNull("the last-resort PQSPK is retained after use");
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
        (await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId)).Should().BeEmpty();
        (await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().BeTrue();
        (await _identityKeyPinStore.GetPinnedKeyAsync(_bobId, _aliceId)).Should().Be(envelope.SenderIdentityKey);
        _payloadSender.SentPayloads.Should().BeEmpty("group-scoped envelopes never trigger a direct-channel share-back");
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
        (await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId))
            .Should().BeEmpty("a group member confirmed active by reconcile must not be quarantined");
        (await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().BeTrue();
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
        (await _pendingHandshakeRepo.GetPendingHandshakesAsync(_bobId, _aliceId)).Should().NotBeEmpty();
        (await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().BeFalse();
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
            ReceivedAtUtc: DateTimeOffset.UtcNow,
            SenderRegistrationId: new RegistrationId(1u)) { RelayIdentityId = TestRelayIdentityId };

        // Act
        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        // Assert: fail-closed before consuming any OPK/PQOPK, creating a session, or activating the contact.
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("IDENTITY_KEY_MISMATCH");

        (await _preKeyStore.CountAvailablePqOneTimePreKeysAsync(_bobId, DeviceId.Primary))
            .Should().Be(1, "the mismatch is rejected before any PQ pre-key is consumed");
        (await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId)).Should().BeFalse();

        var updatedContact = await _contactRepo.GetByPeerIdAsync(_bobId, _aliceId);
        updatedContact!.State.Should().Be(ContactState.PendingOutbound);
    }

    [Test]
    public async Task ReceiveInvitationAsync_CorruptedInnerCiphertext_LeavesPreKeysUnconsumed()
    {
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var envelope = BuildAliceEnvelope(bobBundle, "corrupt me"u8.ToArray());
        var corrupted = envelope.EncryptedPayload.ToArray();
        corrupted[40] ^= 0xFF; // inside the inner AEAD ciphertext — any real/fake auth failure
        envelope = envelope with { EncryptedPayload = corrupted };

        var result = await _handshakeResponder.ReceiveInvitationAsync(envelope);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("HANDSHAKE_DECRYPT_FAILED");
        (await _preKeyStore.CountAvailableOneTimePreKeysAsync(_bobId, DeviceId.Primary))
            .Should().Be(1, "the OPK must not be consumed when AEAD verification fails");
        (await _preKeyStore.CountAvailablePqOneTimePreKeysAsync(_bobId, DeviceId.Primary))
            .Should().Be(1, "the PQOPK must not be consumed when AEAD verification fails");
        (await _sessionRepo.HasActiveSessionAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId))
            .Should().BeFalse();
    }

    [Test]
    public async Task ReceiveInvitationAsync_OutOfOrderPreKeyMessages_DecryptsAll_BurningPreKeysOnce()
    {
        await MakeAliceTrustedContactAsync();
        var bobBundle = CreateBobPreKeyBundle(out var bobSpkPriv, out var bobOpkPriv, out var pqMaterial);
        await StoreBobPreKeysAsync(bobBundle, bobSpkPriv, bobOpkPriv, pqMaterial);

        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        // One X3DH initiation -> one base key shared by all three PreKey envelopes.
        var x3dh = X3dhAgreement.Initiate(_alicePrivKey, _aliceIdentityKey, bobBundle, _cryptoEngine).Value!;
        var aliceSession = DirectRatchetSession.CreateFromX3dhInitiator(
            _aliceId, _aliceDeviceId, _bobId, _bobDeviceId, x3dh,
            bobBundle.SignedPreKey, bobBundle.IdentityKey, _cryptoEngine).Value!;

        InboundHandshakeEnvelope EnvelopeFor(byte[] payloadData)
        {
            var (counter, messageKey, localEphemeralKey) = aliceSession.StepSendingChain(_cryptoEngine).Value;
            var inner = new byte[1 + payloadData.Length];
            inner[0] = AppId.Chat.Value;
            Buffer.BlockCopy(payloadData, 0, inner, 1, payloadData.Length);
            var ratchetHeader = new RatchetHeader(
                localEphemeralKey ?? aliceSession.LocalEphemeralPublicKey!,
                counter,
                aliceSession.PreviousSendingChainLength);
            byte[] packed;
            using (messageKey)
            using (var expanded = messageKey.Expand(counter))
            {
                var aead = _cryptoEngine.EncryptAesGcm(
                    expanded.CipherKey, expanded.Nonce, inner,
                    DirectRatchetSession.BuildCanonicalAssociatedData(_aliceIdentityKey, _bobIdentityKey, ratchetHeader));
                packed = _wirePacker.PackDirectRatchetMessage(ratchetHeader, aead).ToArray();
            }

            return new InboundHandshakeEnvelope(
                RecipientIdentityId: _bobId,
                SenderIdentityId: _aliceId,
                SenderDeviceId: _aliceDeviceId,
                SenderIdentityKey: _aliceIdentityKey,
                SenderEphemeralKey: x3dh.EphemeralPublicKey,
                SignedPreKeyId: 1,
                OneTimePreKeyId: 42,
                PqPreKeyId: bobBundle.PqPreKeyId,
                PqKemCiphertext: x3dh.PqKemCiphertext,
                EncryptedPayload: packed,
                ReceivedAtUtc: DateTimeOffset.UtcNow,
                SenderRegistrationId: new RegistrationId(1u)) { RelayIdentityId = TestRelayIdentityId };
        }

        var env0 = EnvelopeFor("msg0"u8.ToArray());
        var env1 = EnvelopeFor("msg1"u8.ToArray());
        var env2 = EnvelopeFor("msg2"u8.ToArray());

        // Out of order: counter 1 arrives first, then 0, then 2.
        (await _handshakeResponder.ReceiveInvitationAsync(env1)).IsSuccess.Should().BeTrue();
        (await _handshakeResponder.ReceiveInvitationAsync(env0)).IsSuccess.Should().BeTrue();
        (await _handshakeResponder.ReceiveInvitationAsync(env2)).IsSuccess.Should().BeTrue();

        chatHandler.CopiedPayloads.Should().HaveCount(3);
        chatHandler.CopiedPayloads[0].Should().BeEquivalentTo("msg1"u8.ToArray());
        chatHandler.CopiedPayloads[1].Should().BeEquivalentTo("msg0"u8.ToArray());
        chatHandler.CopiedPayloads[2].Should().BeEquivalentTo("msg2"u8.ToArray());

        // The first (Case-2) envelope consumed exactly one OPK + one PQOPK; the Case-1
        // follow-ups touched no pre-keys at all.
        (await _preKeyStore.CountAvailableOneTimePreKeysAsync(_bobId, DeviceId.Primary)).Should().Be(0);
        (await _preKeyStore.CountAvailablePqOneTimePreKeysAsync(_bobId, DeviceId.Primary)).Should().Be(0);
    }

    [Test]
    public async Task EncryptForTargetDevicesAsync_UnacknowledgedSession_WrapsPreKey_UntilPeerReplies()
    {
        var bobBundle = CreateBobPreKeyBundle(out _, out _, out var pqMaterial);
        pqMaterial.PrivateKey.Dispose();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value;

        // Alice initiates -> the active session carries PendingPreKey; the 0-RTT greeting
        // consumed counter 0 on the sending chain. Consent basis for the outbox encryptor.
        await _contactRepo.SaveAsync(new PeerContact(
            _aliceId,
            _bobId,
            ContactNickname.Create("Bob", _bobId),
            PeerTrustLevel.Tofu,
            _timeProvider.UtcNow));
        var initResult = await _handshakeInitiator.InitiateHandshakeAsync(
            _aliceId, _aliceDeviceId, _bobId, relayEndpoint, TestRelayIdentityId, bobBundle,
            AppId.Chat, "first"u8.ToArray());
        initResult.IsSuccess.Should().BeTrue();

        var encryptor = new PairwiseDeviceEncryptor(
            _deviceRegistrationStore,
            _contactRepo,
            _sessionRepo,
            _identityKeyStore,
            _cryptoEngine,
            _wirePacker,
            new Percolator.Application.Services.KeyedSemaphoreLockService(),
            new FakeRelayAnonymousPreKeyClient(),
            _routingRepo,
            _channelRepo,
            new GroupSendEndorsementCoordinator(
                new InMemoryGroupSendEndorsementStore(),
                new FakeZkProofEngine(),
                new InMemoryGroupCredentialsRepository(),
                _channelRepo,
                _timeProvider),
            _timeProvider,
            new InMemoryPeerIdentityKeyPinStore(),
            new FakeRelayDirectory());

        var pairwiseChannelId = ChannelId.DeterministicForDirect(_aliceId, _bobId, TestRelayIdentityId);
        var route = Percolator.Application.Delivery.DeliveryRoute.RelayedOneToOne(
            _bobId, relayEndpoint, TestRelayIdentityId);

        OutboxJob NewJob(byte[] payload) => OutboxJob.Create(
            pairwiseChannelId, _aliceId, _aliceDeviceId, _bobId, _bobDeviceId, route,
            payload, _timeProvider, payloadKind: OutboxPayloadKind.PairwisePlaintext).Value!;

        // While unacknowledged, outgoing payloads are wrapped in a PreKey envelope.
        var job1 = NewJob("second"u8.ToArray());
        (await encryptor.EncryptForTargetDevicesAsync(job1)).IsSuccess.Should().BeTrue();
        var wire1 = job1.CachedDevicePayloads[_bobDeviceId].WireBytes;
        _wirePacker.UnpackHandshakeMessage(_bobId, _aliceId, _aliceDeviceId, wire1, _timeProvider.UtcNow)
            .IsSuccess.Should().BeTrue("an unacknowledged session wraps every message in a PreKey envelope");

        var outer1 = _wirePacker.UnpackHandshakeMessage(
            _bobId, _aliceId, _aliceDeviceId, wire1, _timeProvider.UtcNow).Value!;
        outer1.SenderRegistrationId.Value.Should().Be(1u);
        var inner1 = _wirePacker.UnpackDirectRatchetMessage(
            pairwiseChannelId, _bobId, _aliceId, _aliceDeviceId,
            outer1.EncryptedPayload, _timeProvider.UtcNow).Value!;
        inner1.Header.Counter.Should().Be(1u, "counter 0 was consumed by the 0-RTT greeting");

        // Bob replies -> the record acknowledges the active session, clearing PendingPreKey.
        var record = await _sessionRepo.GetRecordAsync(
            _aliceId, _aliceDeviceId, _bobId, _bobDeviceId, TestRelayIdentityId);
        record!.OnReceiveActive();
        await _sessionRepo.SaveRecordAsync(record);
        record.ActiveSession!.PendingPreKey.Should().BeNull();

        // After acknowledgement, outgoing payloads are plain Whisper messages.
        var job2 = NewJob("third"u8.ToArray());
        (await encryptor.EncryptForTargetDevicesAsync(job2)).IsSuccess.Should().BeTrue();
        var wire2 = job2.CachedDevicePayloads[_bobDeviceId].WireBytes;
        _wirePacker.UnpackHandshakeMessage(_bobId, _aliceId, _aliceDeviceId, wire2, _timeProvider.UtcNow)
            .IsSuccess.Should().BeFalse("an acknowledged session emits a bare DirectSessionPackageProto, not a PreKey envelope");
        var inner2 = _wirePacker.UnpackDirectRatchetMessage(
            pairwiseChannelId, _bobId, _aliceId, _aliceDeviceId, wire2, _timeProvider.UtcNow).Value!;
        inner2.Header.Counter.Should().Be(2u);
    }

    [Test]
    public async Task ReceiveInvitationAsync_LastResortPqSpkReplay_BlockedByDurableGate()
    {
        await MakeAliceTrustedContactAsync();

        // Bob's PQ key is a last-resort PQSPK — retained (never consumed) across handshakes.
        var spkPair = _cryptoEngine.GenerateEphemeralKeyPair();
        var opkPair = _cryptoEngine.GenerateEphemeralKeyPair();
        var (pqPriv, pqPub) = _cryptoEngine.GeneratePqPreKeyPair();
        var spkSig = DeviceLinkProof.FromBytes(_cryptoEngine.SignEd25519(_bobPrivKey, spkPair.PublicKey.Span));
        var pqSig = DeviceLinkProof.FromBytes(_cryptoEngine.SignEd25519(_bobPrivKey, pqPub.Span));

        await _preKeyStore.StoreSignedPreKeyAsync(_bobId, DeviceId.Primary, spkPair.PrivateKey, spkPair.PublicKey, spkSig);
        await _preKeyStore.StoreOneTimePreKeysAsync(_bobId, DeviceId.Primary,
            [new OneTimePreKeyMaterial(42, opkPair.PrivateKey, opkPair.PublicKey)]);
        var pqSpkId = await _preKeyStore.StorePqSignedPreKeyAsync(_bobId, DeviceId.Primary, pqPriv, pqPub, pqSig);

        var bobBundle = new PreKeyBundle(
            _bobDeviceId,
            RegistrationId.GenerateRandom(),
            _bobIdentityKey,
            spkPair.PublicKey,
            spkSig,
            SignedPreKeyId.First,
            pqSpkId,
            pqPub,
            pqSig,
            OneTimePreKeyId: 42,
            OneTimePreKey: opkPair.PublicKey);

        var envelope = BuildAliceEnvelope(bobBundle, "first"u8.ToArray());
        (await _handshakeResponder.ReceiveInvitationAsync(envelope)).IsSuccess.Should().BeTrue();
        (await _preKeyStore.GetPqSignedPreKeyAsync(_bobId, DeviceId.Primary, pqSpkId))
            .Should().NotBeNull("the last-resort PQSPK is retained after a successful handshake");

        // Session state lost (record deleted) and the volatile replay filter cleared —
        // only the durable used-base-key gate can still catch the replay.
        await _sessionRepo.DeleteRecordAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        _replayFilter.AllowAll = true;

        var replay = await _handshakeResponder.ReceiveInvitationAsync(envelope);
        replay.IsSuccess.Should().BeFalse();
        replay.Error!.Code.Should().Be("HANDSHAKE_REPLAY_DETECTED");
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

