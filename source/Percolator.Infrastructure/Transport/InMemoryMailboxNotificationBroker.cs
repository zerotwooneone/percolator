namespace Percolator.Infrastructure.Transport;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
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
/// </summary>
public sealed class InMemoryMailboxNotificationBroker : IMailboxNotificationBroker
{
    private readonly ConcurrentDictionary<RelayDeviceAccountId, List<ChannelWriter<RelayQueuedEnvelopeRecord>>> _subscribers = new();
    private readonly ILogger<InMemoryMailboxNotificationBroker> _logger;
    private int _subscriberCount;
    private long _droppedLivePushCount;

    public InMemoryMailboxNotificationBroker(ILogger<InMemoryMailboxNotificationBroker> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Live mailbox-push subscribers currently attached (read-only gauge).</summary>
    public int SubscriberCount => Volatile.Read(ref _subscriberCount);

    /// <summary>Live pushes dropped on full bounded subscriber channels (read-only cumulative counter).</summary>
    public long DroppedLivePushCount => Interlocked.Read(ref _droppedLivePushCount);

    public IDisposable Subscribe(
        RelayDeviceAccountId account,
        ChannelWriter<RelayQueuedEnvelopeRecord> writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var writers = _subscribers.GetOrAdd(account, _ => new List<ChannelWriter<RelayQueuedEnvelopeRecord>>());
        lock (writers)
        {
            writers.Add(writer);
            Interlocked.Increment(ref _subscriberCount);
            _logger.LogDebug(
                "Mailbox subscriber added for owner {OwnerId} device {DeviceId} (total {Count})",
                account.OwnerIdentityId.Value, account.DeviceId.Value, writers.Count);
        }

        return new Subscription(() =>
        {
            lock (writers)
            {
                writers.Remove(writer);
                Interlocked.Decrement(ref _subscriberCount);
            }
        });
    }

    public void Publish(RelayDeviceAccountId account, RelayQueuedEnvelopeRecord envelope)
    {
        if (!_subscribers.TryGetValue(account, out var writers))
        {
            // The subscriber-list join runs on every missed lookup — only pay for it
            // when a Debug sink is actually attached.
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(
                    "No live mailbox subscribers for owner {OwnerId} device {DeviceId}; envelope {QueueId} waits for next session drain (subscribed devices: {SubscribedAccounts})",
                    account.OwnerIdentityId.Value, account.DeviceId.Value, envelope.QueueId.Value,
                    string.Join(",", _subscribers.Keys.Select(k => $"{k.OwnerIdentityId.Value:N}/{k.DeviceId.Value}")));
            }
            return;
        }

        ChannelWriter<RelayQueuedEnvelopeRecord>[] snapshot;
        lock (writers)
        {
            snapshot = writers.ToArray();
        }

        foreach (var writer in snapshot)
        {
            var accepted = writer.TryWrite(envelope);
            if (!accepted)
            {
                Interlocked.Increment(ref _droppedLivePushCount);
            }

            _logger.LogDebug(
                "Live push of envelope {QueueId} to subscriber of owner {OwnerId} device {DeviceId}: {Result}",
                envelope.QueueId.Value, account.OwnerIdentityId.Value, account.DeviceId.Value,
                accepted ? "accepted" : "channel-full");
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
