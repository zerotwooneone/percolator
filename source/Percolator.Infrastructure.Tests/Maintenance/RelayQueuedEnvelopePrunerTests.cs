using Percolator.Application.Delivery.Events;
using Percolator.Application.Ports;

namespace Percolator.Infrastructure.Tests.Maintenance;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Maintenance;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class RelayQueuedEnvelopePrunerTests
{
    [Test]
    public void Constructor_WithNullPublisher_ThrowsArgumentNullException()
    {
        using var testDb = new SqliteTestDb();
        var store = new SqliteRelayMailboxCapabilityStore(
            testDb.ContextFactory,
            new SystemDateTimeProvider(),
            new InMemoryMailboxNotificationBroker(
                NullLogger<InMemoryMailboxNotificationBroker>.Instance),
            NullLogger<SqliteRelayMailboxCapabilityStore>.Instance);

        var act = () => new RelayQueuedEnvelopePruner(store, null!, TimeProvider.System,
            NullLogger<RelayQueuedEnvelopePruner>.Instance);
        act.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public async Task ExpiredEnvelopes_PurgedInBatches()
    {
        using var testDb = new SqliteTestDb();
        var store = new SqliteRelayMailboxCapabilityStore(
            testDb.ContextFactory,
            new SystemDateTimeProvider(),
            new InMemoryMailboxNotificationBroker(
                NullLogger<InMemoryMailboxNotificationBroker>.Instance),
            NullLogger<SqliteRelayMailboxCapabilityStore>.Instance);

        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new TestTimeProvider(t0);
        var publisher = new FakeEventPublisher();
        var pruner = new RelayQueuedEnvelopePruner(store, publisher, timeProvider,
            NullLogger<RelayQueuedEnvelopePruner>.Instance);

        var account = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);
        var delivery = DeliveryToken.FromSpan(RandomBytes(16));
        await store.RegisterVerifiedAsync(account, delivery, DrainToken.GenerateRandom());
        var routing = await testDb.DbContext.RelayMailboxCapabilities
            .Select(c => c.RoutingToken)
            .SingleAsync();

        const int expiredCount = 1200;
        const int activeCount = 5;

        var expired = new List<RelayQueuedEnvelopeEntity>(expiredCount);
        for (int i = 0; i < expiredCount; i++)
        {
            expired.Add(new RelayQueuedEnvelopeEntity
            {
                QueueId = $"expired-{i}",
                RoutingToken = routing,
                OwnerIdentityId = account.OwnerIdentityId.Value,
                DeviceId = account.DeviceId.Value,
                Ordinal = i,
                EnvelopePayload = new byte[16],
                EnqueuedAtUtc = t0.AddHours(-3),
                ExpiresAtUtc = t0.AddHours(-2).AddSeconds(i)
            });
        }

        var active = new List<RelayQueuedEnvelopeEntity>(activeCount);
        for (int i = 0; i < activeCount; i++)
        {
            active.Add(new RelayQueuedEnvelopeEntity
            {
                QueueId = $"active-{i}",
                RoutingToken = routing,
                OwnerIdentityId = account.OwnerIdentityId.Value,
                DeviceId = account.DeviceId.Value,
                Ordinal = expiredCount + i,
                EnvelopePayload = new byte[16],
                EnqueuedAtUtc = t0,
                ExpiresAtUtc = t0.AddHours(2)
            });
        }

        testDb.DbContext.RelayQueuedEnvelopes.AddRange(expired);
        testDb.DbContext.RelayQueuedEnvelopes.AddRange(active);
        await testDb.DbContext.SaveChangesAsync();

        int totalPurged = await pruner.SweepAsync();

        totalPurged.Should().Be(expiredCount);
        publisher.PublishedEvents.Should().ContainSingle()
            .Which.Should().BeOfType<RelayQueuedEnvelopesPrunedEvent>()
            .Which.PurgedCount.Should().Be(expiredCount);

        var remaining = await testDb.DbContext.RelayQueuedEnvelopes.ToListAsync();
        remaining.Should().HaveCount(activeCount);
        remaining.All(e => e.ExpiresAtUtc > t0).Should().BeTrue();
    }

    [Test]
    public async Task SweepAsync_WhenZeroPurged_DoesNotPublishEvent()
    {
        using var testDb = new SqliteTestDb();
        var store = new SqliteRelayMailboxCapabilityStore(
            testDb.ContextFactory,
            new SystemDateTimeProvider(),
            new InMemoryMailboxNotificationBroker(
                NullLogger<InMemoryMailboxNotificationBroker>.Instance),
            NullLogger<SqliteRelayMailboxCapabilityStore>.Instance);

        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var publisher = new FakeEventPublisher();
        var pruner = new RelayQueuedEnvelopePruner(store, publisher, new TestTimeProvider(t0),
            NullLogger<RelayQueuedEnvelopePruner>.Instance);

        int purgedCount = await pruner.SweepAsync();

        purgedCount.Should().Be(0);
        publisher.PublishedEvents.Should().BeEmpty();
    }

    [Test]
    public async Task Sweep_WithoutSelfHostedRelayIdentity_LeavesRelayTablesUntouched()
    {
        using var testDb = new SqliteTestDb();
        var store = new SqliteRelayMailboxCapabilityStore(
            testDb.ContextFactory,
            new SystemDateTimeProvider(),
            new InMemoryMailboxNotificationBroker(
                NullLogger<InMemoryMailboxNotificationBroker>.Instance),
            NullLogger<SqliteRelayMailboxCapabilityStore>.Instance);

        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var publisher = new FakeEventPublisher();
        var pruner = new RelayQueuedEnvelopePruner(store, publisher, new TestTimeProvider(t0),
            NullLogger<RelayQueuedEnvelopePruner>.Instance,
            selfHostedRelay: new SelfHostedRelayIdentityContext());

        var account = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);
        var delivery = DeliveryToken.FromSpan(RandomBytes(16));
        await store.RegisterVerifiedAsync(account, delivery, DrainToken.GenerateRandom());
        var routing = await testDb.DbContext.RelayMailboxCapabilities
            .Select(c => c.RoutingToken)
            .SingleAsync();

        testDb.DbContext.RelayQueuedEnvelopes.Add(new RelayQueuedEnvelopeEntity
        {
            QueueId = "expired-0",
            RoutingToken = routing,
            OwnerIdentityId = account.OwnerIdentityId.Value,
            DeviceId = account.DeviceId.Value,
            Ordinal = 0,
            EnvelopePayload = new byte[16],
            EnqueuedAtUtc = t0.AddHours(-3),
            ExpiresAtUtc = t0.AddHours(-2)
        });
        await testDb.DbContext.SaveChangesAsync();

        int purgedCount = await pruner.SweepAsync();

        purgedCount.Should().Be(0,
            "a persona session with no self-hosted exchange must not prune relay tables");
        publisher.PublishedEvents.Should().BeEmpty();
        (await testDb.DbContext.RelayQueuedEnvelopes.CountAsync()).Should().Be(1);
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return bytes;
    }
}
