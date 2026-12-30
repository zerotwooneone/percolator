namespace Percolator.Infrastructure.Transport;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// In-process live-envelope notification fanout. Publishers persist before
/// publishing and pushes go via TryWrite, so a full channel drops only the live
/// copy — the envelope still arrives on the next connect's initial replay.
/// Each (owner, device) pair holds exactly one live consumer: a newer subscription
/// displaces the older stream by completing its channel after in-flight items drain.
/// </summary>
public sealed class InMemoryMailboxNotificationBroker : IMailboxNotificationBroker
{
    private readonly ConcurrentDictionary<RelayDeviceAccountId, SubscriberEntry> _subscribers = new();
    private readonly ILogger<InMemoryMailboxNotificationBroker> _logger;
    private int _subscriberCount;
    private long _droppedLivePushCount;
    private long _displacedSubscriberCount;

    public InMemoryMailboxNotificationBroker(ILogger<InMemoryMailboxNotificationBroker> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Live mailbox-push subscribers currently attached (read-only gauge).</summary>
    public int SubscriberCount => Volatile.Read(ref _subscriberCount);

    /// <summary>Live pushes dropped on full bounded subscriber channels (read-only cumulative counter).</summary>
    public long DroppedLivePushCount => Interlocked.Read(ref _droppedLivePushCount);

    /// <summary>Subscribers displaced by a newer stream on the same (owner, device) (read-only cumulative counter).</summary>
    public long DisplacedSubscriberCount => Interlocked.Read(ref _displacedSubscriberCount);

    public IDisposable Subscribe(
        RelayDeviceAccountId account,
        ChannelWriter<RelayQueuedEnvelopeRecord> writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var entry = new SubscriberEntry(writer, () => Interlocked.Decrement(ref _subscriberCount));
        Interlocked.Increment(ref _subscriberCount);

        _subscribers.AddOrUpdate(
            account,
            entry,
            (_, displaced) =>
            {
                Interlocked.Increment(ref _displacedSubscriberCount);
                // Completing the channel ends the older stream after drained items flush.
                displaced.Writer.TryComplete();
                displaced.Release();
                return entry;
            });

        _logger.LogDebug(
            "Mailbox subscriber attached for owner {OwnerId} device {DeviceId}",
            account.OwnerIdentityId.Value, account.DeviceId.Value);

        return new Subscription(() =>
        {
            if (_subscribers.TryRemove(new KeyValuePair<RelayDeviceAccountId, SubscriberEntry>(account, entry)))
            {
                entry.Release();
            }
        });
    }

    /// <summary>
    /// Forcibly ends the account's live stream (unlink / drain-token rotation / account
    /// deletion). Returns true when a subscriber was attached.
    /// </summary>
    public bool Disconnect(RelayDeviceAccountId account)
    {
        if (!_subscribers.TryRemove(account, out var entry))
        {
            return false;
        }

        entry.Writer.TryComplete();
        entry.Release();
        return true;
    }

    public void Publish(RelayDeviceAccountId account, RelayQueuedEnvelopeRecord envelope)
    {
        if (!_subscribers.TryGetValue(account, out var entry))
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(
                    "No live mailbox subscriber for owner {OwnerId} device {DeviceId}; envelope {QueueId} waits for next session drain",
                    account.OwnerIdentityId.Value, account.DeviceId.Value, envelope.QueueId.Value);
            }
            return;
        }

        var accepted = entry.Writer.TryWrite(envelope);
        if (!accepted)
        {
            Interlocked.Increment(ref _droppedLivePushCount);
        }

        _logger.LogDebug(
            "Live push of envelope {QueueId} to subscriber of owner {OwnerId} device {DeviceId}: {Result}",
            envelope.QueueId.Value, account.OwnerIdentityId.Value, account.DeviceId.Value,
            accepted ? "accepted" : "channel-full");
    }

    private sealed class SubscriberEntry
    {
        private readonly Action _release;
        private int _released;

        public SubscriberEntry(ChannelWriter<RelayQueuedEnvelopeRecord> writer, Action release)
        {
            Writer = writer;
            _release = release;
        }

        public ChannelWriter<RelayQueuedEnvelopeRecord> Writer { get; }

        public void Release()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _release();
            }
        }
    }

    private sealed class Subscription : IDisposable
    {
        private readonly Action _unsubscribe;
        private int _disposed;

        public Subscription(Action unsubscribe) => _unsubscribe = unsubscribe;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _unsubscribe();
            }
        }
    }
}
