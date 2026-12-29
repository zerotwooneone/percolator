namespace Percolator.Infrastructure.Tests.Transport;

using System;
using System.Security.Cryptography;
using System.Threading.Channels;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class RelayOpsSnapshotProviderTests
{
    private static readonly DateTimeOffset EnqueuedAt = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Capture_CarriesInjectedCountersVerbatim()
    {
        var clock = new MutableClock(EnqueuedAt);
        var pipeBroker = new InMemoryTransferPipeBroker();
        var swarmRegistry = new InMemorySwarmTrackerRegistry(clock);
        var notificationBroker = new InMemoryMailboxNotificationBroker(
            NullLogger<InMemoryMailboxNotificationBroker>.Instance);
        var rateLimiter = new InMemoryAuthenticatedMemberRateLimiter(
            new AuthenticatedMemberRateLimiterOptions { MaxRequestsPerMinute = 1 }, clock);

        // One unpaired pipe rendezvous: +1 pending, +1 active.
        var join = pipeBroker.JoinOrCreate(RandomNumberGenerator.GetBytes(32), RelayHostingPolicy.Default);
        join.IsSuccess.Should().BeTrue();
        using var handle = join.Value;

        // One announced swarm.
        swarmRegistry.Announce(
            RandomNumberGenerator.GetBytes(32),
            RandomNumberGenerator.GetBytes(32),
            peerRole: 1,
            RelayHostingPolicy.Default).IsSuccess.Should().BeTrue();

        // One bounded subscriber whose second push is dropped.
        var account = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);
        using var subscription = notificationBroker.Subscribe(
            account, Channel.CreateBounded<RelayQueuedEnvelopeRecord>(1).Writer);
        var envelope = new RelayQueuedEnvelopeRecord(
            MailboxQueueId.Parse("q1"), new byte[] { 0xAB }, EnqueuedAt);
        notificationBroker.Publish(account, envelope);
        notificationBroker.Publish(account, envelope);

        // One rate-limit rejection.
        var member = PublicIdentityId.New();
        (await rateLimiter.TryConsumeAsync(member, "mailbox.drain")).Should().BeTrue();
        (await rateLimiter.TryConsumeAsync(member, "mailbox.drain")).Should().BeFalse();

        var provider = new RelayOpsSnapshotProvider(
            pipeBroker, swarmRegistry, notificationBroker, rateLimiter,
            queuedEnvelopeTotal: () => 42L,
            dbPoolWaitCount: () => 7L);

        var snapshot = provider.Capture();

        snapshot.ActivePipeCount.Should().Be(1);
        snapshot.PendingPipeCount.Should().Be(1);
        snapshot.ActiveSwarmCount.Should().Be(1);
        snapshot.NotificationSubscriberCount.Should().Be(1);
        snapshot.QueuedEnvelopeTotal.Should().Be(42L);
        snapshot.DroppedLivePushCount.Should().Be(1L);
        snapshot.RateLimitedDropCount.Should().Be(1L);
        snapshot.DbPoolWaitCount.Should().Be(7L);
    }

    private sealed class MutableClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; }
        public MutableClock(DateTimeOffset now) => UtcNow = now;
    }
}
