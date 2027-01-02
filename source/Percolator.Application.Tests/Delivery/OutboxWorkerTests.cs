using Percolator.Application.Delivery;
using Percolator.Application.Services;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Events;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Delivery;

[TestFixture]
public sealed class OutboxWorkerTests
{
    private InMemoryOutboxRepository _outboxRepo = null!;
    private FakeTransportDispatcher _dispatcher = null!;
    private TestDateTimeProvider _timeProvider = null!;
    private NoOpPairwiseDeviceEncryptor _pairwiseEncryptor = null!;
    private OutboxWorker _worker = null!;

    private ChannelId _channelId;
    private PublicIdentityId _aliceId;
    private PublicIdentityId _bobId;

    [SetUp]
    public void SetUp()
    {
        _timeProvider = new TestDateTimeProvider();
        _outboxRepo = new InMemoryOutboxRepository(_timeProvider);
        _dispatcher = new FakeTransportDispatcher();
        var peerDevices = new InMemoryPeerDeviceRegistrationStore();
        var sessionRepo = new InMemoryRatchetSessionRepository();
        var crypto = new ApplicationTestCryptoEngine();
        var localDevice = new FakeLocalDeviceContext(DeviceId.Primary);
        var healer = new MismatchedDeviceHealer(
            peerDevices,
            sessionRepo,
            new InMemoryPeerContactRepository(),
            new InMemoryPeerMailboxRoutingRepository(),
            new FakeRelayAnonymousPreKeyClient(),
            new GroupSendEndorsementCoordinator(new InMemoryGroupSendEndorsementStore(), new FakeZkProofEngine(), new InMemoryGroupCredentialsRepository(), new InMemoryChannelRepository(), _timeProvider),
            new FakeHandshakeService(),
            crypto,
            localDevice,
            _timeProvider,
            new InMemoryPeerIdentityKeyPinStore(),
            new NoOpChannelLockService(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MismatchedDeviceHealer>.Instance);
        _pairwiseEncryptor = new NoOpPairwiseDeviceEncryptor();
        var groupDist = new FakeGroupKeyDistributionService();
        _worker = new OutboxWorker(_outboxRepo, _dispatcher, _timeProvider, healer, _pairwiseEncryptor, peerDevices, groupDist,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OutboxWorker>.Instance);

        _channelId = ChannelId.New();
        _aliceId = PublicIdentityId.New();
        _bobId = PublicIdentityId.New();
    }

    private sealed class NoOpPairwiseDeviceEncryptor : Percolator.Application.Egress.IPairwiseDeviceEncryptor
    {
        public Percolator.Domain.Common.DomainError? Failure { get; set; }
        public Action<OutboxJob>? OnInvoke { get; set; }

        public ValueTask<Percolator.Domain.Common.DomainResult> EncryptForTargetDevicesAsync(
            OutboxJob job,
            IReadOnlyDictionary<DeviceId, Percolator.Domain.Identities.ValueObjects.PreKeyBundle>? healedBundles = null,
            CancellationToken ct = default)
        {
            OnInvoke?.Invoke(job);
            return ValueTask.FromResult(Failure is null
                ? Percolator.Domain.Common.DomainResult.Success()
                : Percolator.Domain.Common.DomainResult.Failure(Failure.Value));
        }
    }

    [Test]
    public async Task ProcessBatchAsync_WhenTransportSucceeds_MarksJobDelivered()
    {
        // Arrange
        var route = DeliveryRoute.RelayedOneToOne(_bobId, RelayEndpoint.Create("percolator://relay.example.com").Value, PublicIdentityId.New());
        var job = OutboxJob.Create(_channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary, route, "Hello"u8.ToArray(), _timeProvider).Value!;
        await _outboxRepo.SaveAsync(job);

        // Act
        int processed = await _worker.ProcessBatchAsync();

        // Assert
        processed.Should().Be(1);
        job.Status.Should().Be(OutboxStatus.Delivered);
        _dispatcher.DispatchedJobs.Should().HaveCount(1);
    }

    [Test]
    public async Task ProcessBatchAsync_WhenTransientFailure_SchedulesBackoff()
    {
        // Arrange
        _dispatcher.ShouldSucceed = false;
        var route = DeliveryRoute.RelayedOneToOne(_bobId, RelayEndpoint.Create("percolator://relay.example.com").Value, PublicIdentityId.New());
        var job = OutboxJob.Create(_channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary, route, "Hello"u8.ToArray(), _timeProvider).Value!;
        await _outboxRepo.SaveAsync(job);

        // Act
        int processed = await _worker.ProcessBatchAsync();

        // Assert
        processed.Should().Be(1);
        job.Status.Should().Be(OutboxStatus.Pending);
        job.RetryCount.Should().Be(1);
        job.NextAttemptAtUtc.Should().BeAfter(_timeProvider.UtcNow);
    }

    [Test]
    public async Task ProcessBatchAsync_ContactTeardown_DropsJobWithoutResurrectingDeletedRow()
    {
        // A claimed job can outlive DeletePeerAsync: the row is deleted mid-flight and the
        // encryptor's inside-gate check fails CONTACT_TEARDOWN. The worker must drop the
        // job without RecordFailure/SaveAsync — saving would re-insert the deleted row
        // with its unencrypted payload.
        var route = DeliveryRoute.RelayedOneToOne(
            _bobId, RelayEndpoint.Create("percolator://relay.example.com").Value, PublicIdentityId.New());
        var job = OutboxJob.Create(
            _channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary,
            route, "Hello"u8.ToArray(), _timeProvider,
            payloadKind: OutboxPayloadKind.PairwisePlaintext).Value!;
        await _outboxRepo.SaveAsync(job);
        _pairwiseEncryptor.Failure = new Percolator.Domain.Common.DomainError(
            Percolator.Domain.Common.DomainErrorCodes.ContactTeardown, "deleted mid-flight");
        _pairwiseEncryptor.OnInvoke = j => _outboxRepo.Remove(j.Id);

        int processed = await _worker.ProcessBatchAsync();

        processed.Should().Be(1);
        (await _outboxRepo.GetByIdAsync(job.Id)).Should().BeNull(
            "the deleted row must not be resurrected by the terminal save");
        job.RetryCount.Should().Be(0, "teardown is terminal — no retry backoff may be recorded");
        _dispatcher.DispatchedJobs.Should().BeEmpty();
    }

    [Test]
    public async Task ProcessBatchAsync_WhenMaxRetriesExceeded_MarksJobFailed()
    {
        // Arrange
        _dispatcher.ShouldSucceed = false;
        var route = DeliveryRoute.RelayedOneToOne(_bobId, RelayEndpoint.Create("percolator://relay.example.com").Value, PublicIdentityId.New());
        var job = OutboxJob.Create(_channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary, route, "Hello"u8.ToArray(), _timeProvider, maxAttempts: 1).Value!;
        await _outboxRepo.SaveAsync(job);

        // Act
        int processed = await _worker.ProcessBatchAsync();

        // Assert
        processed.Should().Be(1);
        job.Status.Should().Be(OutboxStatus.Failed);
        job.RetryCount.Should().Be(1);
        job.NextAttemptAtUtc.Should().BeNull();
    }

    [Test]
    public void CalculateBackoff_IncreasesExponentiallyWithJitter()
    {
        // Arrange
        var now = DateTimeOffset.UtcNow;

        // Act
        var backoff0 = OutboxRetryPolicy.CalculateNextAttempt(0, now);
        var backoff1 = OutboxRetryPolicy.CalculateNextAttempt(1, now);
        var backoff2 = OutboxRetryPolicy.CalculateNextAttempt(2, now);

        // Assert
        backoff0.Should().BeAfter(now);
        backoff1.Should().BeAfter(backoff0);
        backoff2.Should().BeAfter(backoff1);
    }

    [Test]
    public async Task DormancyEventListener_TransitionsAllIdentityJobsToPausedDormant()
    {
        // Arrange
        var route = DeliveryRoute.RelayedOneToOne(_bobId, RelayEndpoint.Create("percolator://relay.example.com").Value, PublicIdentityId.New());
        var job1 = OutboxJob.Create(_channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary, route, "Job1"u8.ToArray(), _timeProvider).Value!;
        var job2 = OutboxJob.Create(_channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary, route, "Job2"u8.ToArray(), _timeProvider).Value!;
        await _outboxRepo.SaveAsync(job1);
        await _outboxRepo.SaveAsync(job2);

        var listener = new DormancyEventListener(_outboxRepo, _timeProvider);

        // Act
        await listener.HandleAsync(new IdentityDisabledEvent(_aliceId, _timeProvider.UtcNow));

        // Assert
        job1.Status.Should().Be(OutboxStatus.PausedDormant);
        job2.Status.Should().Be(OutboxStatus.PausedDormant);
    }

    [Test]
    public async Task ProcessBatchAsync_IgnoresJobsAlreadyInFlightOrPaused()
    {
        // Arrange
        var route = DeliveryRoute.RelayedOneToOne(_bobId, RelayEndpoint.Create("percolator://relay.example.com").Value, PublicIdentityId.New());
        var inFlightJob = OutboxJob.Create(_channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary, route, "InFlight"u8.ToArray(), _timeProvider).Value!;
        inFlightJob.MarkInFlight();

        var pausedJob = OutboxJob.Create(_channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary, route, "Paused"u8.ToArray(), _timeProvider).Value!;
        pausedJob.PauseForDormancy(_timeProvider);

        var readyJob = OutboxJob.Create(_channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary, route, "Ready"u8.ToArray(), _timeProvider).Value!;

        await _outboxRepo.SaveAsync(inFlightJob);
        await _outboxRepo.SaveAsync(pausedJob);
        await _outboxRepo.SaveAsync(readyJob);

        // Act
        int processed = await _worker.ProcessBatchAsync();

        // Assert: Only the ready job is picked up
        processed.Should().Be(1);
        _dispatcher.DispatchedJobs.Should().HaveCount(1);
        _dispatcher.DispatchedJobs[0].Id.Should().Be(readyJob.Id);
        readyJob.Status.Should().Be(OutboxStatus.Delivered);
        inFlightJob.Status.Should().Be(OutboxStatus.InFlight);
        pausedJob.Status.Should().Be(OutboxStatus.PausedDormant);
    }

    [Test]
    public async Task ProcessBatchAsync_GroupJobDefersWhilePairwiseJobForChannelInFlight()
    {
        // A pairwise SKDM claimed by another worker (InFlight) must block the group
        // fanout — ciphertext must not overtake its distribution key.
        var pairwiseRoute = DeliveryRoute.RelayedOneToOne(
            _bobId, RelayEndpoint.Create("percolator://relay.example.com").Value, PublicIdentityId.New());
        var skdmJob = OutboxJob.Create(
            _channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary,
            pairwiseRoute, "SKDM"u8.ToArray(), _timeProvider,
            payloadKind: OutboxPayloadKind.PairwisePlaintext).Value!;
        skdmJob.MarkInFlight();
        await _outboxRepo.SaveAsync(skdmJob);

        var groupRoute = DeliveryRoute.RelayedGroup(
            _channelId, RelayEndpoint.Create("percolator://relay2.example.com").Value, PublicIdentityId.New());
        var groupJob = OutboxJob.Create(
            _channelId, _aliceId, DeviceId.Primary, null, null,
            groupRoute, "group-ciphertext"u8.ToArray(), _timeProvider).Value!;
        await _outboxRepo.SaveAsync(groupJob);

        int processed = await _worker.ProcessBatchAsync();

        processed.Should().Be(1);
        _dispatcher.DispatchedJobs.Should().BeEmpty("the fanout must wait for the pending SKDM");
        groupJob.Status.Should().Be(OutboxStatus.Pending);
        groupJob.RetryCount.Should().Be(0, "deferral must not burn retry budget");
        groupJob.NextAttemptAtUtc.Should().BeAfter(_timeProvider.UtcNow);
    }

    [Test]
    public async Task ProcessBatchAsync_GroupJobProceedsWhenPairwiseJobForChannelFailed()
    {
        var pairwiseRoute = DeliveryRoute.RelayedOneToOne(
            _bobId, RelayEndpoint.Create("percolator://relay.example.com").Value, PublicIdentityId.New());
        var deadSkdmJob = OutboxJob.Create(
            _channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary,
            pairwiseRoute, "SKDM"u8.ToArray(), _timeProvider,
            payloadKind: OutboxPayloadKind.PairwisePlaintext).Value!;
        deadSkdmJob.MarkInFlight();
        deadSkdmJob.RecordFailure(_timeProvider.UtcNow);
        for (var i = 1; i < OutboxJob.DefaultMaxAttempts; i++)
        {
            deadSkdmJob.RecordFailure(_timeProvider.UtcNow);
        }
        await _outboxRepo.SaveAsync(deadSkdmJob);

        var groupRoute = DeliveryRoute.RelayedGroup(
            _channelId, RelayEndpoint.Create("percolator://relay2.example.com").Value, PublicIdentityId.New());
        var groupJob = OutboxJob.Create(
            _channelId, _aliceId, DeviceId.Primary, null, null,
            groupRoute, "group-ciphertext"u8.ToArray(), _timeProvider).Value!;
        await _outboxRepo.SaveAsync(groupJob);

        int processed = await _worker.ProcessBatchAsync();

        processed.Should().Be(1);
        groupJob.Status.Should().Be(OutboxStatus.Delivered, "a terminally failed SKDM must not block the fanout forever");
        _dispatcher.DispatchedJobs.Should().Contain(j => j.Id == groupJob.Id);
    }

    [Test]
    public async Task ProcessBatchAsync_GroupJobProceedsWhilePairwiseJobSitsInRetryBackoff()
    {
        // Regression: an SKDM that already failed once and is waiting out its retry
        // backoff (e.g. a deleted member's mailbox) must not hold the group fanout
        // hostage — the receiver-side pending-ingress spool/replay recovers late keys.
        var pairwiseRoute = DeliveryRoute.RelayedOneToOne(
            _bobId, RelayEndpoint.Create("percolator://relay.example.com").Value, PublicIdentityId.New());
        var retryingSkdmJob = OutboxJob.Create(
            _channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary,
            pairwiseRoute, "SKDM"u8.ToArray(), _timeProvider,
            payloadKind: OutboxPayloadKind.PairwisePlaintext).Value!;
        retryingSkdmJob.MarkInFlight();
        retryingSkdmJob.RecordFailure(DateTimeOffset.UtcNow.AddMinutes(5));
        await _outboxRepo.SaveAsync(retryingSkdmJob);

        var groupRoute = DeliveryRoute.RelayedGroup(
            _channelId, RelayEndpoint.Create("percolator://relay2.example.com").Value, PublicIdentityId.New());
        var groupJob = OutboxJob.Create(
            _channelId, _aliceId, DeviceId.Primary, null, null,
            groupRoute, "group-ciphertext"u8.ToArray(), _timeProvider).Value!;
        await _outboxRepo.SaveAsync(groupJob);

        int processed = await _worker.ProcessBatchAsync();

        processed.Should().Be(1);
        groupJob.Status.Should().Be(OutboxStatus.Delivered, "a pairwise job in retry backoff must not block the fanout");
        _dispatcher.DispatchedJobs.Should().Contain(j => j.Id == groupJob.Id);
        retryingSkdmJob.Status.Should().Be(OutboxStatus.Pending, "the retrying SKDM keeps its own retry schedule");
    }

    [Test]
    public async Task ProcessBatchAsync_GroupJobDrainsAfterPairwiseInSameBatch()
    {
        // Same-batch ordering: the pairwise SKDM drains before the group job's
        // pending-check runs, so no deferral is needed.
        var pairwiseRoute = DeliveryRoute.RelayedOneToOne(
            _bobId, RelayEndpoint.Create("percolator://relay.example.com").Value, PublicIdentityId.New());
        var skdmJob = OutboxJob.Create(
            _channelId, _aliceId, DeviceId.Primary, _bobId, DeviceId.Primary,
            pairwiseRoute, "SKDM"u8.ToArray(), _timeProvider,
            payloadKind: OutboxPayloadKind.PairwisePlaintext).Value!;
        await _outboxRepo.SaveAsync(skdmJob);

        var groupRoute = DeliveryRoute.RelayedGroup(
            _channelId, RelayEndpoint.Create("percolator://relay2.example.com").Value, PublicIdentityId.New());
        var groupJob = OutboxJob.Create(
            _channelId, _aliceId, DeviceId.Primary, null, null,
            groupRoute, "group-ciphertext"u8.ToArray(), _timeProvider).Value!;
        await _outboxRepo.SaveAsync(groupJob);

        int processed = await _worker.ProcessBatchAsync();

        processed.Should().Be(2);
        skdmJob.Status.Should().Be(OutboxStatus.Delivered);
        groupJob.Status.Should().Be(OutboxStatus.Delivered);
        _dispatcher.DispatchedJobs.IndexOf(skdmJob).Should()
            .BeLessThan(_dispatcher.DispatchedJobs.IndexOf(groupJob), "the SKDM must reach the transport before the fanout");
    }
}
