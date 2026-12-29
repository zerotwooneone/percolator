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
        var second = broker.Subscribe(account, Channel.CreateUnbounded<RelayQueuedEnvelopeRecord>().Writer);
        broker.SubscriberCount.Should().Be(2);

        first.Dispose();
        first.Dispose(); // idempotent — must not double-decrement
        broker.SubscriberCount.Should().Be(1);

        second.Dispose();
        broker.SubscriberCount.Should().Be(0);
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
