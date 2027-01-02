using System.Buffers.Binary;
using Percolator.Application.Handshake;
using Percolator.Application.Ingress;
using Percolator.Application.Profiles;
using Percolator.Application.Services;
using Percolator.Application.Sessions;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Ingress;

[TestFixture]
public sealed class AppHostPipelineTests
{
    private InMemoryIngressFilterService _filterService = null!;
    private InMemoryRatchetSessionRepository _sessionRepo = null!;
    private FakeSignalGroupCipher _groupCipher = null!;
    private InMemoryLocalIdentityKeyStore _identityKeyStore = null!;
    private InMemoryPrivatePreKeyStore _preKeyStore = null!;
    private InMemoryPeerContactRepository _contactRepo = null!;
    private InMemoryPendingHandshakeRepository _pendingHandshakeRepo = null!;
    private FakeHandshakeReplayFilter _replayFilter = null!;
    private ContactRequestCoordinator _coordinator = null!;
    private InMemoryOutboxRepository _outboxRepo = null!;
    private TestDateTimeProvider _timeProvider = null!;
    private ApplicationTestCryptoEngine _cryptoEngine = null!;
    private AppRouter _appRouter = null!;
    private HandshakeResponder _handshakeResponder = null!;
    private NoOpChannelLockService _channelLockService = null!;
    private FakePayloadSender _payloadSender = null!;
    private GroupKeyDistributionService _groupKeyDistributionService = null!;
    private InMemoryChannelRepository _channelRepo = null!;
    private FakeEventPublisher _eventPublisher = null!;
    private FakeGroupStateSynchronizer _groupStateSynchronizer = null!;
    private InboundIngressPipeline _pipeline = null!;
    private FakeDecryptionErrorReceiptSender _receiptSender = null!;
    private FakeRelayAnonymousPreKeyClient _preKeyClient = null!;
    private FakeHandshakeService _handshakeInitiator = null!;

    private static readonly PublicIdentityId TestRelayIdentityId = PublicIdentityId.New();
    private PublicIdentityId _aliceId;
    private DeviceId _aliceDeviceId;
    private PublicIdentityId _bobId;
    private DeviceId _bobDeviceId;
    private ChannelId _channelId;

    [SetUp]
    public void SetUp()
    {
        _filterService = new InMemoryIngressFilterService();
        _sessionRepo = new InMemoryRatchetSessionRepository();
        _groupCipher = new FakeSignalGroupCipher();
        _identityKeyStore = new InMemoryLocalIdentityKeyStore();
        _timeProvider = new TestDateTimeProvider();
        _preKeyStore = new InMemoryPrivatePreKeyStore(_timeProvider);
        _contactRepo = new InMemoryPeerContactRepository();
        _channelRepo = new InMemoryChannelRepository();
        _eventPublisher = new FakeEventPublisher();
        _pendingHandshakeRepo = new InMemoryPendingHandshakeRepository();
        _replayFilter = new FakeHandshakeReplayFilter();
        _coordinator = new ContactRequestCoordinator(_contactRepo, _timeProvider, _eventPublisher);
        _outboxRepo = new InMemoryOutboxRepository();
        _cryptoEngine = new ApplicationTestCryptoEngine();
        _appRouter = new AppRouter();
        _channelLockService = new NoOpChannelLockService();
        _payloadSender = new FakePayloadSender();

        var deviceRegStore = new InMemoryPeerDeviceRegistrationStore();
        var endorsementCoordinator = new GroupSendEndorsementCoordinator(
            new InMemoryGroupSendEndorsementStore(),
            new FakeZkProofEngine(),
            new InMemoryGroupCredentialsRepository(),
            _channelRepo,
            _timeProvider);

        var pinStore = new InMemoryPeerIdentityKeyPinStore();
        _groupStateSynchronizer = new FakeGroupStateSynchronizer();
        _receiptSender = new FakeDecryptionErrorReceiptSender();
        _preKeyClient = new FakeRelayAnonymousPreKeyClient();
        _handshakeInitiator = new FakeHandshakeService();
        var reconcileGate = new Percolator.Application.Groups.GroupReconcileGate(_timeProvider);

        _groupKeyDistributionService = new GroupKeyDistributionService(
            _groupCipher,
            new InMemorySenderKeyDistributionRepository(),
            _sessionRepo,
            _channelRepo,
            _payloadSender,
            new FakePreKeyBundleProvider(),
            new FakeHandshakeService(),
            _timeProvider,
            new PrimaryLocalDeviceContext(),
            new InMemoryPeerContactRepository(),
            deviceRegStore,
            _cryptoEngine,
            new FakeRelayAnonymousPreKeyClient(),
            endorsementCoordinator,
            pinStore,
            _eventPublisher,
            _channelLockService,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GroupKeyDistributionService>.Instance);

        var pendingMembershipConfirmer = new Percolator.Application.Groups.PendingGroupMembershipConfirmer(
            reconcileGate,
            _groupStateSynchronizer,
            _channelRepo,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Percolator.Application.Groups.PendingGroupMembershipConfirmer>.Instance,
            maxAttempts: 3,
            retryDelay: TimeSpan.FromMilliseconds(1));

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
            new FakeLocalDeviceContext(DeviceId.Primary),
            deviceRegStore,
            _groupKeyDistributionService,
            pendingMembershipConfirmer,
            pinStore,
            _channelLockService,
            new FakeSessionWirePacker(),
            _payloadSender,
            new FakeInitialHandshakePayloadProvider(),
            new ShareBackRateLimiter(_timeProvider),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<HandshakeResponder>.Instance);

        _pipeline = new InboundIngressPipeline(
            _filterService,
            _sessionRepo,
            _groupCipher,
            _handshakeResponder,
            _cryptoEngine,
            _appRouter,
            _channelLockService,
            _groupKeyDistributionService,
            _channelRepo,
            _contactRepo,
            _timeProvider,
            _eventPublisher,
            _receiptSender,
            new DecryptionErrorReceiptRateLimiter(_timeProvider),
            _preKeyClient,
            new InMemoryPeerMailboxRoutingRepository(),
            _handshakeInitiator,
            new PrimaryLocalDeviceContext(),
            deviceRegStore,
            endorsementCoordinator,
            pendingMembershipConfirmer,
            pinStore,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<InboundIngressPipeline>.Instance);

        _aliceId = PublicIdentityId.New();
        _aliceDeviceId = DeviceId.Primary;
        _bobId = PublicIdentityId.New();
        _bobDeviceId = new DeviceId(2);
        _channelId = ChannelId.New();
    }

    private (DirectRatchetSession AliceSession, DirectRatchetSession BobSession)? _sessionPairMasters;

    private (DirectRatchetSession AliceSession, DirectRatchetSession BobSession) CreateSessionPair()
    {
        // Memoized masters + clones per call: GenerateEphemeralKeyPair produces a fresh
        // pair per call, so a second pair would carry a different initiator base key that
        // the stored record cannot ratchet to (matching production semantics). Clones keep
        // the masters alive — trial-decrypt commit zeroizes whatever the repo stored.
        if (_sessionPairMasters.HasValue)
        {
            return (_sessionPairMasters.Value.AliceSession.Clone(), _sessionPairMasters.Value.BobSession.Clone());
        }

        var bobSignedPreKey = _cryptoEngine.GenerateEphemeralKeyPair();

        var bundle = new PreKeyBundle(
            _bobDeviceId,
            RegistrationId.GenerateRandom(),
            IdentityKey.FromBytes(new byte[32]),
            bobSignedPreKey.PublicKey,
            DeviceLinkProof.FromBytes(new byte[64]),
            SignedPreKeyId.First,
            PqPreKeyId.First,
            PqTestKeys.DummyPublicKey(),
            PqTestKeys.DummySignature());

        var aliceSession = DirectRatchetSession.InitiateOutbound(
            _aliceId, _aliceDeviceId, _bobId, bundle, IdentityKey.FromBytes(new byte[32]), _cryptoEngine).Value!;

        var bobSession = DirectRatchetSession.InitiateInbound(
            _bobId,
            _bobDeviceId,
            _aliceId,
            _aliceDeviceId,
            IdentityKey.FromBytes(new byte[32]),
            aliceSession.LocalIdentityKey,
            bobSignedPreKey.PrivateKey,
            aliceSession.LocalEphemeralPublicKey!,
            _cryptoEngine).Value!;

        _sessionPairMasters = (aliceSession, bobSession);
        return (aliceSession.Clone(), bobSession.Clone());
    }

    private InboundDirectEnvelope CreateDirectEnvelope(DirectRatchetSession senderSession, AppId appId, byte[] appContent)
    {
        var stepResult = senderSession.StepSendingChain(_cryptoEngine).Value;
        var header = new RatchetHeader(
            senderSession.LocalEphemeralPublicKey!,
            stepResult.MessageCounter,
            senderSession.PreviousSendingChainLength);

        byte[] inner = new byte[1 + appContent.Length];
        inner[0] = appId.Value;
        Buffer.BlockCopy(appContent, 0, inner, 1, appContent.Length);

        byte[] ciphertext;
        using (stepResult.Key)
        using (var expanded = stepResult.Key.Expand(stepResult.MessageCounter))
        {
            ciphertext = _cryptoEngine.EncryptAesGcm(
                expanded.CipherKey,
                expanded.Nonce,
                inner,
                DirectRatchetSession.BuildCanonicalAssociatedData(
                    senderSession.LocalIdentityKey, senderSession.RemoteIdentityKey, header));
        }

        return new InboundDirectEnvelope(
            _channelId,
            _bobId,
            _aliceId,
            _aliceDeviceId,
            header,
            ciphertext,
            _timeProvider.UtcNow)
        {
            RecipientDeviceId = _bobDeviceId,
            RelayIdentityId = TestRelayIdentityId,
            SenderCertificateIdentityKey = IdentityKey.FromBytes(new byte[32])
        };
    }

    [Test]
    public async Task ProcessInboundAsync_DirectMessage_WithRegisteredPlugin_InvokesHandlerDirectly()
    {
        // Arrange
        var (_, bobSession) = CreateSessionPair();
        var bobRecord = new DirectRatchetSessionRecord(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        bobRecord.CommitPeerInitiation(bobSession, NewSessionPlacement.Active);
        await _sessionRepo.SaveRecordAsync(bobRecord);

        var (aliceSessionForSending, _) = CreateSessionPair();
        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        byte[] appContent = "Hello Percolator"u8.ToArray();
        var envelope = CreateDirectEnvelope(aliceSessionForSending, AppId.Chat, appContent);

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeTrue();
        chatHandler.HandledContexts.Should().HaveCount(1);
        var handled = chatHandler.HandledContexts[0];
        handled.AppId.Should().Be(AppId.Chat);
        handled.ChannelId.Should().Be(_channelId);
        chatHandler.CopiedPayloads[0].Should().BeEquivalentTo(appContent);
    }

    [Test]
    public async Task ProcessInboundAsync_DirectMessage_WithUnregisteredAppId_ReturnsUnknownAppIdFailure()
    {
        // Arrange
        var (_, bobSession) = CreateSessionPair();
        var bobRecord = new DirectRatchetSessionRecord(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        bobRecord.CommitPeerInitiation(bobSession, NewSessionPlacement.Active);
        await _sessionRepo.SaveRecordAsync(bobRecord);

        var (aliceSessionForSending, _) = CreateSessionPair();
        byte[] appContent = "Unregistered App Payload"u8.ToArray();
        var unregisteredAppId = new AppId(0xFE);
        var envelope = CreateDirectEnvelope(aliceSessionForSending, unregisteredAppId, appContent);

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("UNKNOWN_APP_ID");
    }

    [Test]
    public async Task ProcessInboundAsync_PayloadExceedingSizeLimit_ReturnsPayloadTooLargeError()
    {
        // Arrange
        byte[] oversized = new byte[InboundIngressPipeline.MaxPayloadBytes + 1];
        var envelope = new InboundDirectEnvelope(
            _channelId,
            _bobId,
            _aliceId,
            _aliceDeviceId,
            new RatchetHeader(DhPublicKey.FromBytes(new byte[32]), 0, 0),
            oversized,
            _timeProvider.UtcNow)
        {
            RelayIdentityId = TestRelayIdentityId,
            SenderCertificateIdentityKey = IdentityKey.FromBytes(new byte[32])
        };

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("PAYLOAD_TOO_LARGE");
    }

    [Test]
    public async Task ProcessInboundAsync_SenderDisabled_AbortsInIngressFilterPhase()
    {
        // Arrange
        _filterService.BlockIdentity(_aliceId);

        var (_, bobSession) = CreateSessionPair();
        var bobRecord = new DirectRatchetSessionRecord(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        bobRecord.CommitPeerInitiation(bobSession, NewSessionPlacement.Active);
        await _sessionRepo.SaveRecordAsync(bobRecord);

        var (aliceSessionForSending, _) = CreateSessionPair();
        var envelope = CreateDirectEnvelope(aliceSessionForSending, AppId.Chat, "Blocked"u8.ToArray());

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("IDENTITY_BLOCKED");
    }

    [Test]
    public async Task ProcessInboundAsync_TamperedCiphertext_FailsAuthentication()
    {
        // Arrange
        var (_, bobSession) = CreateSessionPair();
        var bobRecord = new DirectRatchetSessionRecord(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        bobRecord.CommitPeerInitiation(bobSession, NewSessionPlacement.Active);
        await _sessionRepo.SaveRecordAsync(bobRecord);

        var (aliceSessionForSending, _) = CreateSessionPair();
        var validEnvelope = CreateDirectEnvelope(aliceSessionForSending, AppId.Chat, "Tampered"u8.ToArray());

        byte[] tamperedCiphertext = validEnvelope.Ciphertext.ToArray();
        tamperedCiphertext[0] ^= 0xFF;

        var envelope = new InboundDirectEnvelope(
            validEnvelope.ChannelId,
            validEnvelope.RecipientIdentityId,
            validEnvelope.SenderIdentityId,
            validEnvelope.SenderDeviceId,
            validEnvelope.Header,
            tamperedCiphertext,
            validEnvelope.ReceivedAtUtc)
        {
            RecipientDeviceId = _bobDeviceId,
            RelayIdentityId = TestRelayIdentityId,
            SenderCertificateIdentityKey = validEnvelope.SenderCertificateIdentityKey
        };

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("DECRYPTION_FAILED");
    }

    [Test]
    public async Task ProcessInboundAsync_MissingSession_ReturnsSessionNotFoundFailure()
    {
        // Arrange (Do NOT save session in repository)
        var (aliceSessionForSending, _) = CreateSessionPair();
        var envelope = CreateDirectEnvelope(aliceSessionForSending, AppId.Chat, "Unknown peer"u8.ToArray());

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("SESSION_NOT_FOUND");
    }

    [Test]
    public async Task ProcessInboundAsync_UndecryptableFromUnknownSender_SuppressesDecryptionErrorReceipt()
    {
        // Arrange: no contact, no shared group — a forgotten/unknown peer gets silence
        // (forgotten-peer pin: nothing on A auto-heals a purged relationship).
        var (aliceSessionForSending, _) = CreateSessionPair();
        var envelope = CreateDirectEnvelope(aliceSessionForSending, AppId.Chat, "probe"u8.ToArray());

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("SESSION_NOT_FOUND");
        _receiptSender.SendCount.Should().Be(0);
    }

    [Test]
    public async Task ProcessInboundAsync_UndecryptableFromPendingApprovalContact_SuppressesDecryptionErrorReceipt()
    {
        // Arrange: consent-staged contact may not probe liveness via error receipts.
        var contact = new Percolator.Domain.Identities.Model.PeerContact(
            _bobId,
            _aliceId,
            ContactNickname.Create("Alice", _aliceId),
            Percolator.Domain.Identities.Model.PeerTrustLevel.Verified,
            _timeProvider.UtcNow,
            primaryPublicKey: IdentityKey.FromBytes(new byte[32]),
            state: Percolator.Domain.Identities.Model.ContactState.PendingApproval);
        await _contactRepo.SaveAsync(contact);

        var (aliceSessionForSending, _) = CreateSessionPair();
        var envelope = CreateDirectEnvelope(aliceSessionForSending, AppId.Chat, "probe"u8.ToArray());

        // Act: no stored session -> SESSION_NOT_FOUND -> receipt decision point.
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("SESSION_NOT_FOUND");
        _receiptSender.SendCount.Should().Be(0);
    }

    [Test]
    public async Task ProcessInboundAsync_UndecryptableFromRejectedContact_SuppressesDecryptionErrorReceipt()
    {
        // Arrange: a rejected 1:1 decision carries no receipt authorization either.
        var contact = new Percolator.Domain.Identities.Model.PeerContact(
            _bobId,
            _aliceId,
            ContactNickname.Create("Alice", _aliceId),
            Percolator.Domain.Identities.Model.PeerTrustLevel.Verified,
            _timeProvider.UtcNow,
            primaryPublicKey: IdentityKey.FromBytes(new byte[32]),
            state: Percolator.Domain.Identities.Model.ContactState.Rejected);
        await _contactRepo.SaveAsync(contact);

        var (aliceSessionForSending, _) = CreateSessionPair();
        var envelope = CreateDirectEnvelope(aliceSessionForSending, AppId.Chat, "probe"u8.ToArray());

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("SESSION_NOT_FOUND");
        _receiptSender.SendCount.Should().Be(0);
    }

    [Test]
    public async Task ProcessInboundAsync_UndecryptableFromPendingOutboundContact_EmitsDecryptionErrorReceipt()
    {
        // Arrange: outbound-pending contact retains receipt authorization; a persisted
        // channel supplies the relay endpoint the receipt route requires.
        var contact = new Percolator.Domain.Identities.Model.PeerContact(
            _bobId,
            _aliceId,
            ContactNickname.Create("Alice", _aliceId),
            Percolator.Domain.Identities.Model.PeerTrustLevel.Verified,
            _timeProvider.UtcNow,
            primaryPublicKey: IdentityKey.FromBytes(new byte[32]),
            state: Percolator.Domain.Identities.Model.ContactState.PendingOutbound);
        await _contactRepo.SaveAsync(contact);

        var channel = Percolator.Domain.Channels.Model.DirectChannel.Create(
            _channelId,
            _bobId,
            _aliceId,
            _timeProvider,
            relayEndpoint: RelayEndpoint.Parse("percolator://relay.example.com"),
            relayIdentityId: TestRelayIdentityId).Value!;
        await _channelRepo.SaveDirectAsync(channel);

        var (aliceSessionForSending, _) = CreateSessionPair();
        var envelope = CreateDirectEnvelope(aliceSessionForSending, AppId.Chat, "probe"u8.ToArray());

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("SESSION_NOT_FOUND");
        _receiptSender.SendCount.Should().Be(1);
        _receiptSender.LastRecipientId.Should().Be(_aliceId);
        _receiptSender.LastChannelId.Should().Be(_channelId);
        _receiptSender.LastReceipt!.ContentHint.Should().Be(DecryptionErrorContentHint.Resendable);
    }

    [Test]
    public async Task ProcessInboundAsync_ResendableReceiptFromActiveContact_ArchivesSessionAndReInitiates()
    {
        // Arrange: authorized Resendable receipt — the peer could not decrypt one of
        // our messages, so the broken session is archived and a fresh handshake is
        // initiated against the peer's relay-published pre-key bundle.
        var aliceIdentityKey = IdentityKey.FromBytes(new byte[32]);
        var contact = new Percolator.Domain.Identities.Model.PeerContact(
            _bobId,
            _aliceId,
            ContactNickname.Create("Alice", _aliceId),
            Percolator.Domain.Identities.Model.PeerTrustLevel.Verified,
            _timeProvider.UtcNow,
            primaryPublicKey: aliceIdentityKey,
            state: Percolator.Domain.Identities.Model.ContactState.Active);
        await _contactRepo.SaveAsync(contact);

        // Record keyed under the pipeline's local device (PrimaryLocalDeviceContext).
        var (_, bobSession) = CreateSessionPair();
        var bobRecord = new DirectRatchetSessionRecord(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        bobRecord.CommitPeerInitiation(bobSession, NewSessionPlacement.Active);
        await _sessionRepo.SaveRecordAsync(bobRecord);

        _preKeyClient.BundleToReturn = new PreKeyBundle(
            _aliceDeviceId,
            RegistrationId.GenerateRandom(),
            aliceIdentityKey,
            _cryptoEngine.GenerateEphemeralKeyPair().PublicKey,
            DeviceLinkProof.FromBytes(new byte[64]),
            SignedPreKeyId.First,
            PqPreKeyId.First,
            PqTestKeys.DummyPublicKey(),
            PqTestKeys.DummySignature());

        var envelope = new InboundDecryptionErrorReceiptEnvelope(
            _channelId,
            _bobId,
            _aliceId,
            _aliceDeviceId,
            new DecryptionErrorReceipt(_bobId, DeviceId.Primary, 1234UL, DecryptionErrorContentHint.Resendable),
            _timeProvider.UtcNow)
        {
            SenderCertificateIdentityKey = aliceIdentityKey,
            RelayEndpoint = RelayEndpoint.Parse("percolator://relay.example.com"),
            RelayIdentityId = TestRelayIdentityId
        };

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var record = await _sessionRepo.GetRecordAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        record!.ActiveSession.Should().BeNull("the broken session is archived pending the peer's fresh handshake");
        record.ArchivedSessions.Should().HaveCount(1);
        _preKeyClient.FetchCount.Should().Be(1);
        _preKeyClient.RequestedDevices.Should().ContainSingle().Which.Should().Be(_aliceDeviceId);
        _handshakeInitiator.InitiateCount.Should().Be(1);
    }

    [Test]
    public async Task ProcessInboundAsync_ReceiptFromBlockedContact_IsIgnored()
    {
        // Arrange: blocked contacts cannot trigger healing re-initiations.
        var aliceIdentityKey = IdentityKey.FromBytes(new byte[32]);
        var contact = new Percolator.Domain.Identities.Model.PeerContact(
            _bobId,
            _aliceId,
            ContactNickname.Create("Alice", _aliceId),
            Percolator.Domain.Identities.Model.PeerTrustLevel.Verified,
            _timeProvider.UtcNow,
            primaryPublicKey: aliceIdentityKey);
        contact.Block();
        await _contactRepo.SaveAsync(contact);

        var (_, bobSession) = CreateSessionPair();
        var bobRecord = new DirectRatchetSessionRecord(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        bobRecord.CommitPeerInitiation(bobSession, NewSessionPlacement.Active);
        await _sessionRepo.SaveRecordAsync(bobRecord);

        var envelope = new InboundDecryptionErrorReceiptEnvelope(
            _channelId,
            _bobId,
            _aliceId,
            _aliceDeviceId,
            new DecryptionErrorReceipt(_bobId, DeviceId.Primary, 1234UL, DecryptionErrorContentHint.Resendable),
            _timeProvider.UtcNow)
        {
            SenderCertificateIdentityKey = aliceIdentityKey,
            RelayEndpoint = RelayEndpoint.Parse("percolator://relay.example.com"),
            RelayIdentityId = TestRelayIdentityId
        };

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert: silent no-op — session untouched, no bundle fetch, no re-initiation.
        result.IsSuccess.Should().BeTrue();
        var record = await _sessionRepo.GetRecordAsync(_bobId, DeviceId.Primary, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        record!.ActiveSession.Should().NotBeNull();
        _preKeyClient.FetchCount.Should().Be(0);
        _handshakeInitiator.InitiateCount.Should().Be(0);
    }

    [Test]
    public async Task ProcessInboundAsync_ImplicitReceiptOnNonGroupChannel_IsIgnored()
    {
        // Arrange: Implicit hints redistribute a group sender key — a channel id that
        // resolves to no group must no-op, never re-initiate a pairwise session.
        var aliceIdentityKey = IdentityKey.FromBytes(new byte[32]);
        var contact = new Percolator.Domain.Identities.Model.PeerContact(
            _bobId,
            _aliceId,
            ContactNickname.Create("Alice", _aliceId),
            Percolator.Domain.Identities.Model.PeerTrustLevel.Verified,
            _timeProvider.UtcNow,
            primaryPublicKey: aliceIdentityKey,
            state: Percolator.Domain.Identities.Model.ContactState.Active);
        await _contactRepo.SaveAsync(contact);

        var envelope = new InboundDecryptionErrorReceiptEnvelope(
            _channelId,
            _bobId,
            _aliceId,
            _aliceDeviceId,
            new DecryptionErrorReceipt(_bobId, DeviceId.Primary, 1234UL, DecryptionErrorContentHint.Implicit),
            _timeProvider.UtcNow)
        {
            SenderCertificateIdentityKey = aliceIdentityKey,
            RelayEndpoint = RelayEndpoint.Parse("percolator://relay.example.com"),
            RelayIdentityId = TestRelayIdentityId
        };

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeTrue();
        _preKeyClient.FetchCount.Should().Be(0);
        _handshakeInitiator.InitiateCount.Should().Be(0);
    }

    [Test]
    public async Task ProcessInboundAsync_GroupMessage_DecryptsNativeSenderKeyMessageAndDispatches()
    {
        // Arrange
        var senderCipher = new FakeSignalGroupCipher();
        var distributionResult = await senderCipher.CreateDistributionMessageAsync(
            _channelId, _aliceId, _aliceDeviceId);
        distributionResult.IsSuccess.Should().BeTrue();
        var processResult = await _groupCipher.ProcessDistributionMessageAsync(
            _channelId, _aliceId, _aliceDeviceId, distributionResult.Value!.Message);
        processResult.IsSuccess.Should().BeTrue();

        var chatHandler = new FakeAppPayloadHandler(AppId.Chat);
        _appRouter.RegisterHandler(chatHandler);

        byte[] appContent = "Group Chat Payload"u8.ToArray();
        byte[] inner = new byte[1 + appContent.Length];
        inner[0] = AppId.Chat.Value;
        Buffer.BlockCopy(appContent, 0, inner, 1, appContent.Length);

        var encryptResult = await senderCipher.EncryptGroupMessageAsync(
            _channelId, _aliceId, _aliceDeviceId, inner);
        encryptResult.IsSuccess.Should().BeTrue();

        var group = Percolator.Domain.Channels.Model.GroupChannel.CreateGenesis(
            _channelId,
            _bobId,
            "Test Group",
            _timeProvider,
            RelayEndpoint.Parse("percolator://relay.example.com"),
            initialInvitees: new[] { _aliceId }).Value!;
        group.PromotePendingMember(_aliceId, _timeProvider).IsSuccess.Should().BeTrue();
        await _channelRepo.SaveGroupAsync(group);

        var envelope = new InboundGroupEnvelope(
            _channelId,
            _bobId,
            _aliceId,
            _aliceDeviceId,
            encryptResult.Value!,
            _timeProvider.UtcNow)
        {
            SenderCertificateIdentityKey = IdentityKey.FromBytes(new byte[32])
        };

        // Act
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert
        result.IsSuccess.Should().BeTrue();
        chatHandler.HandledContexts.Should().HaveCount(1);
        chatHandler.CopiedPayloads[0].Should().BeEquivalentTo(appContent);
        _groupCipher.DecryptCallCount.Should().Be(1);
    }

    [Test]
    public async Task ProcessInboundAsync_GroupMessage_NonMemberOrEvictedSender_RejectedBeforeSenderKeyDecrypt()
    {
        var group = Percolator.Domain.Channels.Model.GroupChannel.CreateGenesis(
            _channelId,
            _bobId,
            "Test Group",
            _timeProvider,
            RelayEndpoint.Parse("percolator://relay.example.com")).Value!;
        await _channelRepo.SaveGroupAsync(group);

        var envelope = new InboundGroupEnvelope(
            _channelId,
            _bobId,
            _aliceId, // Not an active member
            _aliceDeviceId,
            SenderKeyMessageBytes.FromSpan(new byte[] { 1, 2, 3, 4 }),
            _timeProvider.UtcNow)
        {
            SenderCertificateIdentityKey = IdentityKey.FromBytes(new byte[32])
        };

        var result = await _pipeline.ProcessInboundAsync(envelope);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        _groupCipher.DecryptCallCount.Should().Be(0);
    }

    [Test]
    public async Task ProcessInboundAsync_SystemControlSenderKeyDistribution_ProcessesNativeDistributionMessage()
    {
        // Arrange: Alice and Bob have an established pairwise direct session. The direct
        // envelope carries this group's channel id and no provenance, so ingress resolves
        // the relay endpoint from the persisted group channel metadata below — the session
        // must be seeded under that same endpoint.
        var groupRelayEndpoint = RelayEndpoint.Parse("percolator://relay.example.com");
        var (_, bobSession) = CreateSessionPair();
        var bobRecord = new DirectRatchetSessionRecord(_bobId, _bobDeviceId, _aliceId, _aliceDeviceId, TestRelayIdentityId);
        bobRecord.CommitPeerInitiation(bobSession, NewSessionPlacement.Active);
        await _sessionRepo.SaveRecordAsync(bobRecord);

        var (aliceSessionForSending, _) = CreateSessionPair();

        // SIM-008 consent gate: both the local recipient (Bob) and the SKDM author (Alice)
        // must be active members of the group.
        var groupResult = Percolator.Domain.Channels.Model.GroupChannel.CreateGenesis(
            _channelId,
            _bobId,
            "Test Group",
            _timeProvider,
            groupRelayEndpoint,
            initialInvitees: new[] { _aliceId });
        groupResult.IsSuccess.Should().BeTrue();
        var group = groupResult.Value!;
        group.PromotePendingMember(_aliceId, _timeProvider).IsSuccess.Should().BeTrue();
        await _channelRepo.SaveGroupAsync(group);

        var distPayload = _groupCipher.CreateDistributionPayloadForTest(_channelId);

        // Package as direct envelope targeting AppId.SystemControl
        var envelope = CreateDirectEnvelope(aliceSessionForSending, AppId.SystemControl, distPayload);

        // Act: Bob receives the direct envelope
        var result = await _pipeline.ProcessInboundAsync(envelope);

        // Assert: Process succeeds and the opaque native distribution message reaches the cipher port
        result.IsSuccess.Should().BeTrue();
        _groupCipher.ProcessDistributionCallCount.Should().Be(1);
    }

    [Test]
    public async Task ProcessGroupAsync_PendingAuthor_ReconcilesFromRelayAndSucceeds_WhileUnknownAuthorSkipsReconcile()
    {
        var group = Percolator.Domain.Channels.Model.GroupChannel.CreateGenesis(
            _channelId,
            _bobId,
            "Test Group",
            _timeProvider,
            RelayEndpoint.Parse("percolator://relay.example.com"),
            initialInvitees: new[] { _aliceId }).Value!;
        await _channelRepo.SaveGroupAsync(group);

        _groupStateSynchronizer.OnReconcile = async (cid, _) =>
        {
            var g = await _channelRepo.GetGroupByIdAsync(cid);
            g!.PromotePendingMember(_aliceId, _timeProvider);
            await _channelRepo.SaveGroupAsync(g);
            return Percolator.Domain.Common.DomainResult.Success();
        };

        var groupEnvelope = new InboundGroupEnvelope(
            _channelId,
            _bobId,
            _aliceId,
            _aliceDeviceId,
            SenderKeyMessageBytes.FromSpan(new byte[] { 1, 2, 3, 4 }),
            _timeProvider.UtcNow)
        {
            SenderCertificateIdentityKey = IdentityKey.FromBytes(new byte[32])
        };

        var result = await _pipeline.ProcessInboundAsync(groupEnvelope);
        _groupStateSynchronizer.CallCount.Should().Be(1);
        result.Error.Code.Should().NotBe("UNAUTHORIZED_GROUP");

        // Unknown / non-pending sender -> zero reconcile calls
        var outsiderId = PublicIdentityId.New();
        var outsiderEnvelope = new InboundGroupEnvelope(
            _channelId,
            _bobId,
            outsiderId,
            DeviceId.Primary,
            SenderKeyMessageBytes.FromSpan(new byte[] { 1, 2, 3, 4 }),
            _timeProvider.UtcNow)
        {
            SenderCertificateIdentityKey = IdentityKey.FromBytes(new byte[32])
        };

        var outsiderResult = await _pipeline.ProcessInboundAsync(outsiderEnvelope);
        outsiderResult.IsFailure.Should().BeTrue();
        outsiderResult.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        _groupStateSynchronizer.CallCount.Should().Be(1);
    }

    [Test]
    public async Task ProcessGroupAsync_PendingAuthorReconcileFails_EnforcesCooldownAndRejectsUnauthorizedGroup()
    {
        var group = Percolator.Domain.Channels.Model.GroupChannel.CreateGenesis(
            _channelId,
            _aliceId,
            "Test Group",
            _timeProvider,
            initialInvitees: [_bobId]).Value!;
        await _channelRepo.SaveGroupAsync(group);

        _groupStateSynchronizer.OnReconcile = (_, _) =>
            ValueTask.FromResult(Percolator.Domain.Common.DomainResult.Failure(
                new Percolator.Domain.Common.DomainError("RELAY_UNREACHABLE", "Relay down.")));

        var frame = new InboundGroupEnvelope(
            _channelId,
            _aliceId,
            _bobId,
            new DeviceId(1),
            Percolator.Domain.Security.ValueObjects.SenderKeyMessageBytes.FromSpan(new byte[] { 1, 2, 3 }),
            _timeProvider.UtcNow)
        {
            SenderCertificateIdentityKey = Percolator.Domain.Identities.ValueObjects.IdentityKey.FromBytes(new byte[32])
        };

        var first = await _pipeline.ProcessInboundAsync(frame);
        first.IsFailure.Should().BeTrue();
        first.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        _groupStateSynchronizer.CallCount.Should().Be(1);

        var second = await _pipeline.ProcessInboundAsync(frame);
        second.IsFailure.Should().BeTrue();
        second.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        _groupStateSynchronizer.CallCount.Should().Be(1);
    }

    private sealed class FakeGroupStateSynchronizer : Percolator.Application.Ports.IGroupStateSynchronizer
    {
        public Func<ChannelId, PublicIdentityId, ValueTask<Percolator.Domain.Common.DomainResult>>? OnReconcile { get; set; }
        public int CallCount { get; private set; }

        public ValueTask<Percolator.Domain.Common.DomainResult> ReconcileFromRelayAsync(
            ChannelId channelId,
            PublicIdentityId localOwnerId,
            CancellationToken ct = default)
        {
            CallCount++;
            return OnReconcile is not null
                ? OnReconcile(channelId, localOwnerId)
                : ValueTask.FromResult(Percolator.Domain.Common.DomainResult.Success());
        }
    }
}
