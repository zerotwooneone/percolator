using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.IngressControl;
using Percolator.Apps.FileTransfer.Features.Runtime;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Apps.FileTransfer.Tests.TestDoubles;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.FileTransfer.Tests.Features.IngressControl.Tests;

[TestFixture]
public sealed class IngressControlTests
{
    private FakeDateTimeProvider _clock = null!;
    private InMemoryTransferSessionRepository _sessionRepository = null!;
    private InMemoryFilterPolicyRepository _policyRepository = null!;
    private IPayloadSerializer _serializer = null!;
    private RecordingPayloadSender _payloadSender = null!;
    private TransferSessionRuntime _runtime = null!;
    private InMemoryTransferSessionTransportStore _transportStore = null!;

    [SetUp]
    public void SetUp()
    {
        _clock = new FakeDateTimeProvider();
        _sessionRepository = new InMemoryTransferSessionRepository();
        _policyRepository = new InMemoryFilterPolicyRepository();
        _transportStore = new InMemoryTransferSessionTransportStore();
        _serializer = new TestPayloadSerializer();
        _payloadSender = new RecordingPayloadSender();
        _runtime = new TransferSessionRuntime(
            new FakeTransferPeerTransport(),
            new InMemoryTransferSessionCertificateStore(),
            new RecordingTrackerPort(),
            new InMemoryDesktopFileStorage(),
            new RecordingTransferRateLimiter(),
            _clock,
            new InMemoryEventBusForTests(),
            _serializer,
            new DirectBackgroundPayloadDispatcher(_payloadSender),
            new InMemoryTransferSessionCheckpointStore(),
            new TransferSessionRuntimeOptions(),
            new FakeRelayTransferCredentialClient(),
            new FakeRelayDirectory());
    }

    [TearDown]
    public async Task TearDown()
    {
        await _runtime.DisposeAsync();
    }

    [Test]
    public void UT_ING_01_EdgeFilterSilentDiscardWhenPluginDisabled()
    {
        FileTransferIngressFilter filter = new(_policyRepository);
        filter.IsEnabled.Should().BeFalse();
        FileTransferIngressFilter.PrivacyNotice.Should().NotBeNullOrWhiteSpace();

        InboundPayloadContext context = new(
            ChannelId.New(),
            PublicIdentityId.New(),
            PublicIdentityId.New(),
            DeviceId.Primary,
            AppId.FileTransferControl,
            new byte[] { (byte)FileTransferControlOpcode.Offer },
            DateTimeOffset.UtcNow);

        IngressDecision decision = filter.Evaluate(context);

        decision.Should().Be(IngressDecision.DiscardSilently);
    }

    [Test]
    public async Task UT_ING_02_IngressPeerBlockingPolicyEnforcement()
    {
        PublicIdentityId recipientId = PublicIdentityId.New();
        PublicIdentityId blockedPeer = PublicIdentityId.New();
        await _policyRepository.SavePolicyAsync(FileTransferFilterPolicy.DefaultPermissive(recipientId).BlockPeer(blockedPeer));

        FileTransferIngressFilter filter = new(_policyRepository)
        {
            IsEnabled = true
        };

        InboundPayloadContext context = new(
            ChannelId.New(),
            recipientId,
            blockedPeer,
            DeviceId.Primary,
            AppId.FileTransferControl,
            new byte[] { (byte)FileTransferControlOpcode.Offer },
            DateTimeOffset.UtcNow);

        IngressDecision decision = filter.Evaluate(context);

        decision.Should().Be(IngressDecision.DiscardSilently);
    }

    [Test]
    public async Task UT_ING_03_IngressRelayUriBlockingPolicyEnforcement()
    {
        PublicIdentityId recipientId = PublicIdentityId.New();
        PublicIdentityId senderId = PublicIdentityId.New();
        RelayPipeEndpointUri blockedRelay = RelayPipeEndpointUri.Parse("https://malicious-relay.com/pipe");
        await _policyRepository.SavePolicyAsync(FileTransferFilterPolicy.DefaultPermissive(recipientId).BlockRelay(blockedRelay));

        FileTransferPayloadHandler handler = new(_sessionRepository, _policyRepository, _serializer, _clock, new InMemoryBlobStorageService(), _runtime, new DirectBackgroundPayloadDispatcher(_payloadSender), new InMemoryTransferSessionCertificateStore(), _transportStore, new FakeChannelRelayLookup());

        TransferSessionId sessionId = TransferSessionId.New();
        FileTransferOfferPayload offer = CreateValidOffer(sessionId, relayUri: blockedRelay);
        byte[] payloadBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.Offer, offer);

        InboundPayloadContext context = new(
            ChannelId.FromGuid(sessionId.Value),
            recipientId,
            senderId,
            DeviceId.Primary,
            AppId.FileTransferControl,
            payloadBytes,
            DateTimeOffset.UtcNow);

        DomainResult result = await handler.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        IReadOnlyList<TransferSession> active = await _sessionRepository.GetActiveSessionsAsync();
        active.Should().BeEmpty();
    }

    [Test]
    public async Task UT_ING_04_IngressOfferStagingForAllowedPeer()
    {
        FileTransferPayloadHandler handler = new(_sessionRepository, _policyRepository, _serializer, _clock, new InMemoryBlobStorageService(), _runtime, new DirectBackgroundPayloadDispatcher(_payloadSender), new InMemoryTransferSessionCertificateStore(), _transportStore, new FakeChannelRelayLookup());

        TransferSessionId sessionId = TransferSessionId.New();
        FileTransferOfferPayload offer = CreateValidOffer(sessionId);
        byte[] payloadBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.Offer, offer);

        PublicIdentityId senderId = PublicIdentityId.New();
        InboundPayloadContext context = new(
            ChannelId.FromGuid(sessionId.Value),
            PublicIdentityId.New(),
            senderId,
            DeviceId.Primary,
            AppId.FileTransferControl,
            payloadBytes,
            DateTimeOffset.UtcNow);

        DomainResult result = await handler.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        TransferSession? staged = await _sessionRepository.GetSessionByIdAsync(sessionId);
        staged.Should().NotBeNull();
        staged!.State.Should().Be(TransferSessionState.PendingConsent);
    }

    [Test]
    public void UT_ING_05_OfferRejectionOnBundleFileCountOverflow()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        TransferBundleSummary summary = TransferBundleSummary.Create(
            RootBundleName.Parse("OverflowBundle"),
            TotalBundleBytes.FromBytes(1000),
            FileCount.FromInt(250_001), // Cap is 250,000
            ChunkSizeBytes.Default,
            ChunkCount.FromInt(1),
            MerkleRoot.FromBytes(new byte[32]));

        FileTransferOfferPayload offer = new(
            sessionId,
            summary,
            ManifestDistribution.FromInline(InlineManifestData.FromBytes(new byte[10])),
            SwarmRendezvousId.Generate(),
            StreamAuthToken.Generate(),
            RelayRendezvous: null,
            DirectCandidates: []);

        ValidationResult validation = IngressTransferOfferValidator.ValidateOffer(offer);
        validation.IsValid.Should().BeFalse();
    }

    [Test]
    public void UT_ING_06_OfferRejectionOnBundleChunkCountOverflow()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        TransferBundleSummary summary = TransferBundleSummary.Create(
            RootBundleName.Parse("OverflowChunks"),
            TotalBundleBytes.FromBytes(1000),
            FileCount.FromInt(1),
            ChunkSizeBytes.Default,
            ChunkCount.FromInt(1_000_001), // Cap is 1,000,000
            MerkleRoot.FromBytes(new byte[32]));

        FileTransferOfferPayload offer = new(
            sessionId,
            summary,
            ManifestDistribution.FromInline(InlineManifestData.FromBytes(new byte[10])),
            SwarmRendezvousId.Generate(),
            StreamAuthToken.Generate(),
            RelayRendezvous: null,
            DirectCandidates: []);

        ValidationResult validation = IngressTransferOfferValidator.ValidateOffer(offer);
        validation.IsValid.Should().BeFalse();
    }

    [Test]
    public void UT_ING_07_OfferRejectionOnBundleByteSizeOverflow()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        TransferBundleSummary summary = TransferBundleSummary.Create(
            RootBundleName.Parse("OverflowBytes"),
            TotalBundleBytes.FromBytes(16_000_000_000_001L), // Cap is 16 TB
            FileCount.FromInt(1),
            ChunkSizeBytes.Default,
            ChunkCount.FromInt(1),
            MerkleRoot.FromBytes(new byte[32]));

        FileTransferOfferPayload offer = new(
            sessionId,
            summary,
            ManifestDistribution.FromInline(InlineManifestData.FromBytes(new byte[10])),
            SwarmRendezvousId.Generate(),
            StreamAuthToken.Generate(),
            RelayRendezvous: null,
            DirectCandidates: []);

        ValidationResult validation = IngressTransferOfferValidator.ValidateOffer(offer);
        validation.IsValid.Should().BeFalse();
    }

    [Test]
    public void UT_ING_08_InBandManifestEnvelopeOverflowRejection()
    {
        byte[] oversizedBytes = new byte[49_153]; // Cap is 48 KB (49,152 bytes)
        Action act = () => InlineManifestData.FromBytes(oversizedBytes);
        act.Should().Throw<ArgumentException>();
    }

    [Test]
    public void UT_ING_09_RemoteManifestBlobSizeBoundsVerification()
    {
        TransferSessionId sessionId = TransferSessionId.New();
        TransferBundleSummary summary = TransferBundleSummary.Create(
            RootBundleName.Parse("RemoteBlobOverflow"),
            TotalBundleBytes.FromBytes(10_000_000),
            FileCount.FromInt(1),
            ChunkSizeBytes.Default,
            ChunkCount.FromInt(1),
            MerkleRoot.FromBytes(new byte[32]));

        ManifestBlobDescriptor blob = new(
            new BlobId("abcdef123456"),
            ChunkHash.FromBytes(new byte[32]),
            TotalBundleBytes.FromBytes(8_388_609L), // Cap is 8 MB (8,388,608 bytes)
            RelayPipeEndpointUri.Parse("https://relay.example.com:5100/pipe"));

        FileTransferOfferPayload offer = new(
            sessionId,
            summary,
            ManifestDistribution.FromBlob(blob),
            SwarmRendezvousId.Generate(),
            StreamAuthToken.Generate(),
            RelayRendezvous: null,
            DirectCandidates: []);

        ValidationResult validation = IngressTransferOfferValidator.ValidateOffer(offer);
        validation.IsValid.Should().BeFalse();
    }

    [Test]
    public async Task UT_ING_10_InboundCancellationFromAuthorizedInitiator()
    {
        FileTransferPayloadHandler handler = new(_sessionRepository, _policyRepository, _serializer, _clock, new InMemoryBlobStorageService(), _runtime, new DirectBackgroundPayloadDispatcher(_payloadSender), new InMemoryTransferSessionCertificateStore(), _transportStore, new FakeChannelRelayLookup());

        TransferSessionId sessionId = TransferSessionId.New();
        PublicIdentityId initiatorId = PublicIdentityId.New();

        TransferManifest manifest = TransferManifest.Create(
            sessionId,
            RootBundleName.Parse("CancelTest"),
            ChunkSizeBytes.Default,
            MerkleTreeBuilder.BuildFromLeaves([ChunkHash.FromBytes(new byte[32])]),
            [new FileEntry(FileIndex.FromInt(0), SanitizedRelativePath.Parse("test.bin"), FileSizeBytes.FromBytes(100), BundleByteOffset.Zero, FileLastModifiedUtc.FromDateTimeOffset(DateTimeOffset.UtcNow))]);

        TransferSession session = TransferSession.CreateIncomingStaged(sessionId, initiatorId, manifest, SeedRatio.Zero, _clock);
        await _sessionRepository.SaveSessionAsync(session);

        FileTransferCancelPayload cancel = new(sessionId, TransferTerminationReason.SenderCancelled);
        byte[] payloadBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.Cancel, cancel);

        InboundPayloadContext context = new(
            ChannelId.FromGuid(sessionId.Value),
            PublicIdentityId.New(),
            initiatorId,
            DeviceId.Primary,
            AppId.FileTransferControl,
            payloadBytes,
            DateTimeOffset.UtcNow);

        DomainResult result = await handler.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        TransferSession? updated = await _sessionRepository.GetSessionByIdAsync(sessionId);
        updated!.State.Should().Be(TransferSessionState.Cancelled);
    }

    [Test]
    public async Task UT_ING_11_InboundCancellationFromUnauthorizedThirdParty()
    {
        FileTransferPayloadHandler handler = new(_sessionRepository, _policyRepository, _serializer, _clock, new InMemoryBlobStorageService(), _runtime, new DirectBackgroundPayloadDispatcher(_payloadSender), new InMemoryTransferSessionCertificateStore(), _transportStore, new FakeChannelRelayLookup());

        TransferSessionId sessionId = TransferSessionId.New();
        byte[] idBytes1 = new byte[16];
        idBytes1[0] = 1;
        PublicIdentityId initiatorId = PublicIdentityId.FromBytes(idBytes1);

        TransferManifest manifest = TransferManifest.Create(
            sessionId,
            RootBundleName.Parse("UnauthorizedCancelTest"),
            ChunkSizeBytes.Default,
            MerkleTreeBuilder.BuildFromLeaves([ChunkHash.FromBytes(new byte[32])]),
            [new FileEntry(FileIndex.FromInt(0), SanitizedRelativePath.Parse("test.bin"), FileSizeBytes.FromBytes(100), BundleByteOffset.Zero, FileLastModifiedUtc.FromDateTimeOffset(DateTimeOffset.UtcNow))]);

        TransferSession session = TransferSession.CreateIncomingStaged(sessionId, initiatorId, manifest, SeedRatio.Zero, _clock);
        await _sessionRepository.SaveSessionAsync(session);

        byte[] attackerBytes = new byte[16];
        attackerBytes[0] = 99;
        PublicIdentityId attackerId = PublicIdentityId.FromBytes(attackerBytes);

        FileTransferCancelPayload cancel = new(sessionId, TransferTerminationReason.SenderCancelled);
        byte[] payloadBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.Cancel, cancel);

        InboundPayloadContext context = new(
            ChannelId.FromGuid(sessionId.Value),
            PublicIdentityId.New(),
            attackerId,
            DeviceId.Primary,
            AppId.FileTransferControl,
            payloadBytes,
            DateTimeOffset.UtcNow);

        DomainResult result = await handler.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        TransferSession? unchanged = await _sessionRepository.GetSessionByIdAsync(sessionId);
        unchanged!.State.Should().Be(TransferSessionState.PendingConsent);
    }

    private FileTransferOfferPayload CreateValidOffer(TransferSessionId sessionId, RelayPipeEndpointUri? relayUri = null)
    {
        TransferManifest manifest = TransferManifest.Create(
            sessionId,
            RootBundleName.Parse("ValidBundle"),
            ChunkSizeBytes.Default,
            MerkleTreeBuilder.BuildFromLeaves([ChunkHash.FromBytes(new byte[32])]),
            [new FileEntry(FileIndex.FromInt(0), SanitizedRelativePath.Parse("file.bin"), FileSizeBytes.FromBytes(1024), BundleByteOffset.Zero, FileLastModifiedUtc.FromDateTimeOffset(DateTimeOffset.UtcNow))]);

        ReadOnlyMemory<byte> manifestBytes = _serializer.Serialize(manifest);

        TransferBundleSummary summary = TransferBundleSummary.Create(
            manifest.RootName,
            manifest.TotalSize,
            manifest.TotalFiles,
            ChunkSizeBytes.Default,
            manifest.TotalChunks,
            manifest.MerkleTree.Root);

        RelayRendezvousDescriptor? relay = relayUri != null
            ? new RelayRendezvousDescriptor(relayUri, RelayPipeToken.FromBytes(new byte[32]))
            : null;

        return new FileTransferOfferPayload(
            sessionId,
            summary,
            ManifestDistribution.FromInline(InlineManifestData.FromSpan(manifestBytes.Span)),
            SwarmRendezvousId.Generate(),
            StreamAuthToken.Generate(),
            relay,
            DirectCandidates: []);
    }

    [TestCase("https://127.0.0.1/manifest")]
    [TestCase("https://untrusted-relay.example.com/manifest")]
    public async Task InboundRemoteManifestBlob_IgnoresPeerEndpointUri_FetchesFromChannelResolvedRelay(string endpointUri)
    {
        // The descriptor's RelayEndpointUri is a peer-supplied dial hint only — it is neither
        // validated nor dialed (a sender's own 127.0.0.1 is legitimate cross-host). The blob is
        // fetched from the channel's locally resolved relay endpoint instead.
        InMemoryBlobStorageService blobStorage = new();
        FakeChannelRelayLookup channelRelayLookup = new();
        FileTransferPayloadHandler handler = new(
            _sessionRepository,
            _policyRepository,
            _serializer,
            _clock,
            blobStorage,
            _runtime,
            new DirectBackgroundPayloadDispatcher(_payloadSender),
            new InMemoryTransferSessionCertificateStore(),
            _transportStore,
            channelRelayLookup);

        TransferSessionId sessionId = TransferSessionId.New();
        ManifestBlobDescriptor blob = new(
            new BlobId("abcdef123456"),
            ChunkHash.FromBytes(new byte[32]),
            TotalBundleBytes.FromBytes(1024),
            RelayPipeEndpointUri.Parse(endpointUri));
        FileTransferOfferPayload offer = CreateValidOffer(sessionId) with
        {
            Manifest = ManifestDistribution.FromBlob(blob)
        };
        byte[] payloadBytes = FileTransferControlFraming.FramePayload(_serializer, FileTransferControlOpcode.Offer, offer);

        PublicIdentityId recipientId = PublicIdentityId.New();
        DomainResult result = await handler.HandleInboundAsync(new InboundPayloadContext(
            ChannelId.FromGuid(sessionId.Value),
            recipientId,
            PublicIdentityId.New(),
            DeviceId.Primary,
            AppId.FileTransferControl,
            payloadBytes,
            _clock.UtcNow));

        result.IsSuccess.Should().BeTrue(); // silent discard: blob not found at channel relay
        blobStorage.DownloadCallCount.Should().Be(1);
        blobStorage.LastDownloadedReference!.RelayEndpointUri.Should()
            .Be(channelRelayLookup.EndpointToReturn!.ToUri().ToString());
        (await _sessionRepository.GetActiveSessionsAsync()).Should().BeEmpty();
    }

    [Test]
    public async Task UT_ING_09_PolicyLookupIsScopedToRecipientOwnerNotSender()
    {
        PublicIdentityId recipientId = PublicIdentityId.New();
        PublicIdentityId senderId = PublicIdentityId.New();

        // Policy saved under senderId blocks a peer; recipient's policy is default permissive.
        // Inbound message to recipientId from senderId must NOT be dropped by sender's policy.
        PublicIdentityId otherPeer = PublicIdentityId.New();
        await _policyRepository.SavePolicyAsync(FileTransferFilterPolicy.DefaultPermissive(senderId).BlockPeer(otherPeer));

        FileTransferIngressFilter filter = new(_policyRepository)
        {
            IsEnabled = true
        };

        InboundPayloadContext allowedContext = new(
            ChannelId.New(),
            recipientId,
            senderId,
            DeviceId.Primary,
            AppId.FileTransferControl,
            new byte[] { (byte)FileTransferControlOpcode.Offer },
            DateTimeOffset.UtcNow);

        IngressDecision allowedDecision = await filter.EvaluateAsync(allowedContext);
        allowedDecision.Should().Be(IngressDecision.Accept, "Recipient's policy has no block on sender");

        // Now save a policy under recipientId blocking senderId
        await _policyRepository.SavePolicyAsync(FileTransferFilterPolicy.DefaultPermissive(recipientId).BlockPeer(senderId));

        IngressDecision blockedDecision = await filter.EvaluateAsync(allowedContext);
        blockedDecision.Should().Be(IngressDecision.DiscardSilently, "Recipient's policy blocks sender");
    }
}
