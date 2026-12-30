using Percolator.Application.Delivery;

namespace Percolator.Infrastructure.Tests.Persistence.Outbox;

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public class SqliteOutboxRepositoryTests
{
    private SqliteTestDb _testDb = null!;
    private SqliteOutboxRepository _repository = null!;
    private SqlOutboxQueryService _queryService = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repository = new SqliteOutboxRepository(_testDb.ContextFactory, new Percolator.Infrastructure.Common.SystemDateTimeProvider());
        _queryService = new SqlOutboxQueryService(_testDb.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    [Test]
    public async Task EnqueueAndDequeue_TransitionsStateCleanly()
    {
        // Arrange
        var jobId = Guid.NewGuid();
        var channelId = ChannelId.New();
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com:5143").Value!;
        var deliveryToken = DeliveryToken.FromSpan(new byte[16]);
        var route = new DeliveryRoute(DeliveryRouteType.RelayedOneToOne, Domain.Identities.PublicIdentityId.New(), relayEndpoint, Domain.Identities.PublicIdentityId.New(), deliveryToken);
        byte[] payload = Encoding.UTF8.GetBytes("EncryptedPayloadBlob");

        var job = OutboxJob.Rehydrate(
            jobId,
            channelId,
            ownerId,
            Percolator.Domain.Identities.ValueObjects.DeviceId.Primary,
            null,
            null,
            route,
            payload,
            OutboxStatus.Pending,
            retryCount: 0,
            maxAttempts: 5,
            createdAtUtc: DateTimeOffset.UtcNow,
            nextAttemptAtUtc: DateTimeOffset.UtcNow.AddMinutes(-1));

        // Act - Save pending job
        await _repository.SaveAsync(job);

        var retrieved = await _repository.GetByIdAsync(jobId);
        retrieved.Should().NotBeNull();
        retrieved!.Status.Should().Be(OutboxStatus.Pending);
        retrieved.Payload.ToArray().Should().Equal(payload);

        // Transition to InFlight
        var inFlightJob = OutboxJob.Rehydrate(
            jobId,
            channelId,
            ownerId,
            Percolator.Domain.Identities.ValueObjects.DeviceId.Primary,
            null,
            null,
            route,
            payload,
            OutboxStatus.InFlight,
            retryCount: 1,
            maxAttempts: 5,
            createdAtUtc: job.CreatedAtUtc,
            nextAttemptAtUtc: DateTimeOffset.UtcNow.AddSeconds(30));

        await _repository.SaveAsync(inFlightJob);

        var retrievedInFlight = await _repository.GetByIdAsync(jobId);
        retrievedInFlight.Should().NotBeNull();
        retrievedInFlight!.Status.Should().Be(OutboxStatus.InFlight);
        retrievedInFlight.RetryCount.Should().Be(1);
    }

    [Test]
    public async Task SaveAndLoad_PreservesCachedDevicePayloads()
    {
        // Arrange: a pending job carrying per-device pre-encrypted wire payloads.
        var jobId = Guid.NewGuid();
        var channelId = ChannelId.New();
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com:5143").Value!;
        var route = new DeliveryRoute(DeliveryRouteType.RelayedOneToOne, Domain.Identities.PublicIdentityId.New(), relayEndpoint, Domain.Identities.PublicIdentityId.New(), null);

        var cached = new Dictionary<Percolator.Domain.Identities.ValueObjects.DeviceId, (RegistrationId RegistrationId, ReadOnlyMemory<byte> WireBytes)>
        {
            [new Percolator.Domain.Identities.ValueObjects.DeviceId(1)] = (new RegistrationId(100), new byte[] { 0xDE, 0xAD }),
            [new Percolator.Domain.Identities.ValueObjects.DeviceId(7)] = (new RegistrationId(16383), new byte[] { 0xBE, 0xEF, 0x00 })
        };

        var job = OutboxJob.Rehydrate(
            jobId,
            channelId,
            ownerId,
            Percolator.Domain.Identities.ValueObjects.DeviceId.Primary,
            null,
            null,
            route,
            new byte[] { 0x42 },
            OutboxStatus.Pending,
            retryCount: 0,
            maxAttempts: 5,
            createdAtUtc: DateTimeOffset.UtcNow,
            nextAttemptAtUtc: DateTimeOffset.UtcNow.AddMinutes(-1),
            cachedDevicePayloads: cached);

        // Act
        await _repository.SaveAsync(job);
        var retrieved = await _repository.GetByIdAsync(jobId);

        // Assert
        retrieved.Should().NotBeNull();
        retrieved!.CachedDevicePayloads.Should().HaveCount(2);
        retrieved.CachedDevicePayloads[new Percolator.Domain.Identities.ValueObjects.DeviceId(1)].RegistrationId
            .Should().Be(new RegistrationId(100));
        retrieved.CachedDevicePayloads[new Percolator.Domain.Identities.ValueObjects.DeviceId(1)].WireBytes
            .ToArray().Should().Equal(new byte[] { 0xDE, 0xAD });
        retrieved.CachedDevicePayloads[new Percolator.Domain.Identities.ValueObjects.DeviceId(7)].RegistrationId
            .Should().Be(new RegistrationId(16383));
        retrieved.CachedDevicePayloads[new Percolator.Domain.Identities.ValueObjects.DeviceId(7)].WireBytes
            .ToArray().Should().Equal(new byte[] { 0xBE, 0xEF, 0x00 });
    }

    [Test]
    public async Task GetDuePendingJobsAsync_ReturnsOnlyDuePendingJobs_OrderedByNextAttempt()
    {
        // Arrange
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var channelId = ChannelId.New();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com:5143").Value!;
        var route = new DeliveryRoute(DeliveryRouteType.RelayedOneToOne, Domain.Identities.PublicIdentityId.New(), relayEndpoint, Domain.Identities.PublicIdentityId.New(), null);
        var now = DateTimeOffset.UtcNow;

        // Due Pending job 1 (due 10 min ago)
        var dueJob1 = OutboxJob.Rehydrate(
            Guid.NewGuid(), channelId, ownerId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, null, null, route,
            new byte[] { 1 }, OutboxStatus.Pending, 0, 5, now.AddMinutes(-20), now.AddMinutes(-10));

        // Due Pending job 2 (due 5 min ago)
        var dueJob2 = OutboxJob.Rehydrate(
            Guid.NewGuid(), channelId, ownerId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, null, null, route,
            new byte[] { 2 }, OutboxStatus.Pending, 0, 5, now.AddMinutes(-20), now.AddMinutes(-5));

        // Future Pending job (due in 10 min)
        var futureJob = OutboxJob.Rehydrate(
            Guid.NewGuid(), channelId, ownerId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, null, null, route,
            new byte[] { 3 }, OutboxStatus.Pending, 0, 5, now, now.AddMinutes(10));

        // InFlight job
        var inFlightJob = OutboxJob.Rehydrate(
            Guid.NewGuid(), channelId, ownerId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, null, null, route,
            new byte[] { 4 }, OutboxStatus.InFlight, 0, 5, now, now.AddMinutes(-10));

        // Delivered job
        var deliveredJob = OutboxJob.Rehydrate(
            Guid.NewGuid(), channelId, ownerId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, null, null, route,
            new byte[] { 5 }, OutboxStatus.Delivered, 0, 5, now, now.AddMinutes(-10));

        await _repository.SaveAsync(dueJob1);
        await _repository.SaveAsync(dueJob2);
        await _repository.SaveAsync(futureJob);
        await _repository.SaveAsync(inFlightJob);
        await _repository.SaveAsync(deliveredJob);

        // Act
        var dueJobs = await _repository.GetDuePendingJobsAsync(now, limit: 10);

        // Assert - Only dueJob1 and dueJob2 returned, ordered by NextAttemptAtUtc
        dueJobs.Should().HaveCount(2);
        dueJobs[0].Id.Should().Be(dueJob1.Id);
        dueJobs[1].Id.Should().Be(dueJob2.Id);
    }

    [Test]
    public async Task SaveAsync_WhenDelivered_ScrubsPayloadBytesInStorage()
    {
        // Arrange
        var jobId = Guid.NewGuid();
        var channelId = ChannelId.New();
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com:5143").Value!;
        var route = new DeliveryRoute(DeliveryRouteType.RelayedOneToOne, Domain.Identities.PublicIdentityId.New(), relayEndpoint, Domain.Identities.PublicIdentityId.New(), null);
        byte[] payload = Encoding.UTF8.GetBytes("SensibleSecretPayloadData");

        var deliveredJob = OutboxJob.Rehydrate(
            jobId,
            channelId,
            ownerId,
            Percolator.Domain.Identities.ValueObjects.DeviceId.Primary,
            null,
            null,
            route,
            payload,
            OutboxStatus.Delivered,
            retryCount: 1,
            maxAttempts: 5,
            createdAtUtc: DateTimeOffset.UtcNow,
            nextAttemptAtUtc: null);

        // Act - Save as Delivered
        await _repository.SaveAsync(deliveredJob);

        // Assert - Raw SQLite column is scrubbed to 0 bytes
        await using var cmd = _testDb.Connection.CreateCommand();
        cmd.CommandText = "SELECT payload FROM ops_outbox_jobs WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", jobId);
        var rawPayload = (byte[]?)await cmd.ExecuteScalarAsync();
        rawPayload.Should().NotBeNull();
        rawPayload!.Length.Should().Be(0);

        // Assert - CQRS query service still projects summary cleanly
        var summary = await _queryService.GetJobSummaryByIdAsync(jobId);
        summary.Should().NotBeNull();
        summary!.Id.Should().Be(jobId);
        summary.Status.Should().Be(OutboxStatus.Delivered);
    }

    [Test]
    public async Task ClaimDuePendingJobsAsync_AtomicallyLeasesPendingJobs()
    {
        // Arrange
        var jobId = Guid.NewGuid();
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com:5143").Value!;
        var job = OutboxJob.Rehydrate(
            jobId,
            ChannelId.New(),
            Domain.Identities.PublicIdentityId.New(),
            Percolator.Domain.Identities.ValueObjects.DeviceId.Primary,
            null,
            null,
            new DeliveryRoute(DeliveryRouteType.RelayedOneToOne, Domain.Identities.PublicIdentityId.New(), relayEndpoint, Domain.Identities.PublicIdentityId.New(), null),
            Encoding.UTF8.GetBytes("Payload"),
            OutboxStatus.Pending,
            retryCount: 0,
            maxAttempts: 5,
            createdAtUtc: DateTimeOffset.UtcNow,
            nextAttemptAtUtc: DateTimeOffset.UtcNow.AddMinutes(-5));

        await _repository.SaveAsync(job);

        // Act
        var claimed = await _repository.ClaimDuePendingJobsAsync(10, "worker-1", TimeSpan.FromMinutes(2));

        // Assert
        claimed.Should().HaveCount(1);
        claimed[0].Id.Should().Be(jobId);
        claimed[0].Status.Should().Be(OutboxStatus.InFlight);

        // A second concurrent claim finds no due jobs
        var secondClaim = await _repository.ClaimDuePendingJobsAsync(10, "worker-2", TimeSpan.FromMinutes(2));
        secondClaim.Should().BeEmpty();
    }
}
