namespace Percolator.Infrastructure.Transport;

using System;
using Percolator.Application.Hosting;

/// <summary>
/// <see cref="IRelayOpsSnapshot"/> over the in-memory relay components —
/// strictly coarse aggregate counters via atomic reads, zero database queries.
/// The two persistence-side aggregates (<see cref="RelayOpsSnapshot.QueuedEnvelopeTotal"/>
/// and <see cref="RelayOpsSnapshot.DbPoolWaitCount"/>) arrive as
/// composition-supplied sample delegates so this provider never reaches into
/// hot tables or concrete persistence types.
/// </summary>
public sealed class RelayOpsSnapshotProvider : IRelayOpsSnapshot
{
    private readonly InMemoryTransferPipeBroker _pipeBroker;
    private readonly InMemorySwarmTrackerRegistry _swarmRegistry;
    private readonly InMemoryMailboxNotificationBroker _notificationBroker;
    private readonly InMemoryAuthenticatedMemberRateLimiter _rateLimiter;
    private readonly Func<long> _queuedEnvelopeTotal;
    private readonly Func<long> _dbPoolWaitCount;

    public RelayOpsSnapshotProvider(
        InMemoryTransferPipeBroker pipeBroker,
        InMemorySwarmTrackerRegistry swarmRegistry,
        InMemoryMailboxNotificationBroker notificationBroker,
        InMemoryAuthenticatedMemberRateLimiter rateLimiter,
        Func<long> queuedEnvelopeTotal,
        Func<long> dbPoolWaitCount)
    {
        ArgumentNullException.ThrowIfNull(pipeBroker);
        ArgumentNullException.ThrowIfNull(swarmRegistry);
        ArgumentNullException.ThrowIfNull(notificationBroker);
        ArgumentNullException.ThrowIfNull(rateLimiter);
        ArgumentNullException.ThrowIfNull(queuedEnvelopeTotal);
        ArgumentNullException.ThrowIfNull(dbPoolWaitCount);

        _pipeBroker = pipeBroker;
        _swarmRegistry = swarmRegistry;
        _notificationBroker = notificationBroker;
        _rateLimiter = rateLimiter;
        _queuedEnvelopeTotal = queuedEnvelopeTotal;
        _dbPoolWaitCount = dbPoolWaitCount;
    }

    public RelayOpsSnapshot Capture() => new(
        ActivePipeCount: _pipeBroker.ActivePipeCount,
        PendingPipeCount: _pipeBroker.PendingPipeCount,
        ActiveSwarmCount: _swarmRegistry.ActiveSwarmCount,
        NotificationSubscriberCount: _notificationBroker.SubscriberCount,
        QueuedEnvelopeTotal: _queuedEnvelopeTotal(),
        DroppedLivePushCount: _notificationBroker.DroppedLivePushCount,
        RateLimitedDropCount: _rateLimiter.RateLimitedDropCount,
        DbPoolWaitCount: _dbPoolWaitCount());
}
