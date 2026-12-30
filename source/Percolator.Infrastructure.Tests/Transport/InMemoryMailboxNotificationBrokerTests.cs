namespace Percolator.Infrastructure.Tests.Transport;

using System;
using System.Threading.Channels;
using FluentAssertions;
using NUnit.Framework;
using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class InMemoryMailboxNotificationBrokerTests
{
    private static readonly DateTimeOffset EnqueuedAt = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static RelayDeviceAccountId NewAccount() => new(PublicIdentityId.New(), DeviceId.Primary);

    private static RelayQueuedEnvelopeRecord Envelope(string queueId) => new(
        MailboxQueueId.Parse(queueId), new byte[] { 0xAB }, EnqueuedAt);

    [Test]
    public void SubscriberCount_TracksAttachAndExactlyOnceDispose()
    {
        var broker = new InMemoryMailboxNotificationBroker(
            NullLogger<InMemoryMailboxNotificationBroker>.Instance);
        var account = NewAccount();

        broker.SubscriberCount.Should().Be(0);

        var first = broker.Subscribe(account, Channel.CreateUnbounded<RelayQueuedEnvelopeRecord>().Writer);
        var otherAccount = NewAccount();
        var second = broker.Subscribe(otherAccount, Channel.CreateUnbounded<RelayQueuedEnvelopeRecord>().Writer);
        broker.SubscriberCount.Should().Be(2);

        first.Dispose();
        first.Dispose(); // idempotent — must not double-decrement
        broker.SubscriberCount.Should().Be(1);

        second.Dispose();
        broker.SubscriberCount.Should().Be(0);
    }

    [Test]
    public async Task Subscribe_SameAccount_DisplacesOlderSubscriber()
    {
        var broker = new InMemoryMailboxNotificationBroker(
            NullLogger<InMemoryMailboxNotificationBroker>.Instance);
        var account = NewAccount();

        var olderChannel = Channel.CreateUnbounded<RelayQueuedEnvelopeRecord>();
        using var older = broker.Subscribe(account, olderChannel.Writer);
        broker.SubscriberCount.Should().Be(1);

        // A newer stream on the same (owner, device) displaces the older one.
        var newerChannel = Channel.CreateUnbounded<RelayQueuedEnvelopeRecord>();
        using var newer = broker.Subscribe(account, newerChannel.Writer);

        broker.SubscriberCount.Should().Be(1);
        broker.DisplacedSubscriberCount.Should().Be(1L);

        // The displaced channel completes so its stream reader loop terminates.
        (await olderChannel.Reader.WaitToReadAsync()).Should().BeFalse();

        // Pushes reach only the newer subscriber.
        broker.Publish(account, Envelope("q1"));
        newerChannel.Reader.TryRead(out var delivered).Should().BeTrue();
        delivered!.QueueId.Value.Should().Be("q1");
    }

    [Test]
    public async Task Disconnect_EndsLiveStreamAndReleasesSlot()
    {
        var broker = new InMemoryMailboxNotificationBroker(
            NullLogger<InMemoryMailboxNotificationBroker>.Instance);
        var account = NewAccount();

        var channel = Channel.CreateUnbounded<RelayQueuedEnvelopeRecord>();
        using var subscription = broker.Subscribe(account, channel.Writer);

        broker.Disconnect(account).Should().BeTrue();
        broker.SubscriberCount.Should().Be(0);
        (await channel.Reader.WaitToReadAsync()).Should().BeFalse();

        broker.Disconnect(account).Should().BeFalse();
    }

    [Test]
    public void DisplacedSubscriber_Dispose_DoesNotDecrementOrRemoveNewer()
    {
        var broker = new InMemoryMailboxNotificationBroker(
            NullLogger<InMemoryMailboxNotificationBroker>.Instance);
        var account = NewAccount();

        var older = broker.Subscribe(account, Channel.CreateUnbounded<RelayQueuedEnvelopeRecord>().Writer);
        using var newer = broker.Subscribe(account, Channel.CreateUnbounded<RelayQueuedEnvelopeRecord>().Writer);

        older.Dispose();
        broker.SubscriberCount.Should().Be(1);
    }

    [Test]
    public void Publish_FullBoundedChannel_DropsLiveCopyAndCounts()
    {
        var broker = new InMemoryMailboxNotificationBroker(
            NullLogger<InMemoryMailboxNotificationBroker>.Instance);
        var account = NewAccount();

        var channel = Channel.CreateBounded<RelayQueuedEnvelopeRecord>(1);
        using var subscription = broker.Subscribe(account, channel.Writer);

        broker.Publish(account, Envelope("q1")); // accepted — fills the channel
        broker.Publish(account, Envelope("q2")); // dropped — live copy only

        broker.DroppedLivePushCount.Should().Be(1L);
        channel.Reader.TryRead(out var delivered).Should().BeTrue();
        delivered!.QueueId.Value.Should().Be("q1");
    }

    [Test]
    public void Publish_NoSubscribers_IsNotCountedAsDrop()
    {
        var broker = new InMemoryMailboxNotificationBroker(
            NullLogger<InMemoryMailboxNotificationBroker>.Instance);

        broker.Publish(NewAccount(), Envelope("q1"));

        broker.DroppedLivePushCount.Should().Be(0L);
    }
}
