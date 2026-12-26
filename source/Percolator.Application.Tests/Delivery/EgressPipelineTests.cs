using Percolator.Application.Delivery;
using Percolator.Application.Egress;
using Percolator.Application.Services;
using Percolator.Application.Sessions;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;
using PluginRoute = Percolator.PluginSdk.DeliveryRoute;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Delivery;

[TestFixture]
public sealed class EgressPipelineTests
{
    private InMemoryRatchetSessionRepository _sessionRepo = null!;
    private FakeSignalGroupCipher _groupCipher = null!;
    private FakeSessionWirePacker _sessionWirePacker = null!;
    private ApplicationTestCryptoEngine _cryptoEngine = null!;
    private InMemoryOutboxRepository _outboxRepo = null!;
    private TestDateTimeProvider _timeProvider = null!;
    private NoOpChannelLockService _channelLockService = null!;
    private InMemoryPeerMailboxRoutingRepository _routingRepo = null!;
    private InMemoryChannelRepository _channelRepo = null!;
    private FakeEventPublisher _eventPublisher = null!;
    private FakeGroupKeyDistributionService _groupKeyDistributionService = null!;
    private OutboundEgressPipeline _egressPipeline = null!;

    private PublicIdentityId _aliceId;
    private DeviceId _aliceDeviceId;
    private PublicIdentityId _bobId;
    private DeviceId _bobDeviceId;
    private ChannelId _channelId;
    private PublicIdentityId _relayIdentityId;

    [SetUp]
    public void SetUp()
    {
        _sessionRepo = new InMemoryRatchetSessionRepository();
        _groupCipher = new FakeSignalGroupCipher();
        _sessionWirePacker = new FakeSessionWirePacker();
        _cryptoEngine = new ApplicationTestCryptoEngine();
        _outboxRepo = new InMemoryOutboxRepository();
        _routingRepo = new InMemoryPeerMailboxRoutingRepository();
        _channelRepo = new InMemoryChannelRepository();
        _timeProvider = new TestDateTimeProvider();
        _channelLockService = new NoOpChannelLockService();
        _eventPublisher = new FakeEventPublisher();

        _groupKeyDistributionService = new FakeGroupKeyDistributionService();

        var endorsementCoordinator = new Percolator.Application.Services.GroupSendEndorsementCoordinator(
            new Percolator.Application.Services.InMemoryGroupSendEndorsementStore(),
            new FakeZkProofEngine(),
            new InMemoryGroupCredentialsRepository(),
            _channelRepo,
            _timeProvider);

        var pairwiseSender = new PairwisePayloadSender(
            _outboxRepo,
            _routingRepo,
            _channelRepo,
            _timeProvider,
            _eventPublisher,
            new FakeLocalDeviceContext(DeviceId.Primary),
            endorsementCoordinator);

        _egressPipeline = new OutboundEgressPipeline(
            pairwiseSender,
            _groupCipher,
            _sessionWirePacker,
            _outboxRepo,
            _routingRepo,
            _channelRepo,
            _timeProvider,
            _channelLockService,
            _eventPublisher,
            _groupKeyDistributionService,
            new PrimaryLocalDeviceContext());

        _aliceId = PublicIdentityId.New();
        _aliceDeviceId = DeviceId.Primary;
        _bobId = PublicIdentityId.New();
        _bobDeviceId = new DeviceId(2);
        _channelId = ChannelId.New();
        _relayIdentityId = PublicIdentityId.New();
    }

    private async Task<DirectRatchetSession> SetupActiveRatchetSessionAsync()
    {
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
        var record = new DirectRatchetSessionRecord(_aliceId, _aliceDeviceId, _bobId, _bobDeviceId, _relayIdentityId);
        record.InstallLocalInitiation(aliceSession);
        await _sessionRepo.SaveRecordAsync(record);
        return aliceSession;
    }

    [Test]
    public async Task DispatchAsync_AlwaysPersistsJobToOutboxFirst()
    {
        // Arrange
        await SetupActiveRatchetSessionAsync();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value;
        var directChannel = DirectChannel.Create(_channelId, _aliceId, _bobId, _timeProvider, relayEndpoint: relayEndpoint, relayIdentityId: _relayIdentityId).Value!;
        await _channelRepo.SaveDirectAsync(directChannel);
        await _routingRepo.SaveAsync(new PeerMailboxRoutingCapability(_aliceId, _bobId, _relayIdentityId, DeliveryToken.FromBytesOwned(new byte[16]), relayEndpoint, _timeProvider.UtcNow));

        var context = new OutboundPayloadContext(
            _channelId,
            _aliceId,
            _bobId,
            _bobDeviceId,
            AppId.Chat,
            "Hello Bob"u8.ToArray(),
            PluginRoute.RelayedOneToOne);

        // Act
        var result = await _egressPipeline.SendPayloadAsync(context);

        // Assert
        result.IsSuccess.Should().BeTrue();
        _outboxRepo.AllJobs.Should().HaveCount(1);
        var job = _outboxRepo.AllJobs.First();
        job.ChannelId.Should().Be(_channelId);
        job.OwnerIdentityId.Should().Be(_aliceId);
        job.RecipientIdentityId.Should().Be(_bobId);
        job.Status.Should().Be(OutboxStatus.Pending);
    }

    [Test]
    public async Task SendPairwisePayloadAsync_GroupScopedPayload_DoesNotUseTransportChannelLock()
    {
        // Arrange: hold the transport correlation channel lock, reproducing the lazy SKDM
        // fan-out nested inside the group broadcast sender-key lock. Pairwise ratchet crypto
        // must use the pairwise session lock instead of reacquiring this group channel lock.
        var keyedLockService = new KeyedSemaphoreLockService();
        using var transportChannelLock = await keyedLockService.AcquireLockAsync(_channelId);
        var endorsementCoordinator = new Percolator.Application.Services.GroupSendEndorsementCoordinator(
            new Percolator.Application.Services.InMemoryGroupSendEndorsementStore(),
            new FakeZkProofEngine(),
            new InMemoryGroupCredentialsRepository(),
            _channelRepo,
            _timeProvider);

        var pairwiseSender = new PairwisePayloadSender(
            _outboxRepo,
            _routingRepo,
            _channelRepo,
            _timeProvider,
            _eventPublisher,
            new FakeLocalDeviceContext(DeviceId.Primary),
            endorsementCoordinator);

        await SetupActiveRatchetSessionAsync();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value;
        var groupChannel = GroupChannel.CreateGenesis(_channelId, _aliceId, "Test Group", _timeProvider, relayEndpoint: relayEndpoint, relayIdentityId: _relayIdentityId).Value!;
        await _channelRepo.SaveGroupAsync(groupChannel);
        await _routingRepo.SaveAsync(new PeerMailboxRoutingCapability(_aliceId, _bobId, _relayIdentityId, DeliveryToken.FromBytesOwned(new byte[16]), relayEndpoint, _timeProvider.UtcNow));

        var context = new OutboundPayloadContext(
            _channelId,
            _aliceId,
            _bobId,
            _bobDeviceId,
            AppId.SystemControl,
            "SKDM"u8.ToArray(),
            PluginRoute.RelayedOneToOne);

        // Act
        var sendTask = pairwiseSender.SendPairwisePayloadAsync(context).AsTask();
        var completedTask = await Task.WhenAny(sendTask, Task.Delay(TimeSpan.FromSeconds(1)));

        // Assert
        completedTask.Should().BeSameAs(sendTask, "the pairwise sender must not wait on the already-held group channel lock");
        var result = await sendTask;
        result.IsSuccess.Should().BeTrue();
        _outboxRepo.AllJobs.Should().HaveCount(1);
    }

    [Test]
    public async Task DispatchGroupBroadcast_DispatchesSingleFramedPayload()
    {
        // Arrange
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value;
        var groupChannel = GroupChannel.CreateGenesis(_channelId, _aliceId, "Test Group", _timeProvider, relayEndpoint: relayEndpoint, relayIdentityId: _relayIdentityId).Value!;
        await _channelRepo.SaveGroupAsync(groupChannel);

        var distributionResult = await _groupCipher.CreateDistributionMessageAsync(
            _channelId, _aliceId, DeviceId.Primary);
        distributionResult.IsSuccess.Should().BeTrue();

        var context = new OutboundPayloadContext(
            _channelId,
            _aliceId,
            null, // Group broadcast (no single recipient)
            default,
            AppId.Chat,
            "Group Announcement"u8.ToArray(),
            PluginRoute.RelayedGroup);

        // Act
        var result = await _egressPipeline.SendPayloadAsync(context);

        // Assert
        result.IsSuccess.Should().BeTrue();
        _outboxRepo.AllJobs.Should().HaveCount(1);
        var job = _outboxRepo.AllJobs.First();
        job.RecipientIdentityId.Should().BeNull();
        job.Route.Type.Should().Be(DeliveryRouteType.RelayedGroup);
        job.Payload.Span[0].Should().Be(0x44, "the outbox payload must be the opaque native SenderKeyMessageBytes");
        _groupCipher.EncryptCallCount.Should().Be(1);
    }
}

