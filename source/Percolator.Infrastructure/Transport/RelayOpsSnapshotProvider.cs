namespace Percolator.Infrastructure.Transport;

using System;
using Percolator.Application.Hosting;

/// <summary>
/// <see cref="IRelayOpsSnapshot"/> over the in-memory relay components —
/// strictly coarse aggregate counters via atomic reads, zero database queries.
/// Only counters with a real in-memory source are emitted; persistence-side
/// aggregates have no cheap atomic sampler and are deliberately absent rather
/// than faked.
/// </summary>
public sealed class RelayOpsSnapshotProvider : IRelayOpsSnapshot
{
    private readonly InMemoryTransferPipeBroker _pipeBroker;
    private readonly InMemorySwarmTrackerRegistry _swarmRegistry;
    private readonly InMemoryMailboxNotificationBroker _notificationBroker;
    private readonly InMemoryAuthenticatedMemberRateLimiter _rateLimiter;

    public RelayOpsSnapshotProvider(
        InMemoryTransferPipeBroker pipeBroker,
        InMemorySwarmTrackerRegistry swarmRegistry,
        InMemoryMailboxNotificationBroker notificationBroker,
        InMemoryAuthenticatedMemberRateLimiter rateLimiter)
    {
        ArgumentNullException.ThrowIfNull(pipeBroker);
        ArgumentNullException.ThrowIfNull(swarmRegistry);
        ArgumentNullException.ThrowIfNull(notificationBroker);
        ArgumentNullException.ThrowIfNull(rateLimiter);

        _pipeBroker = pipeBroker;
        _swarmRegistry = swarmRegistry;
        _notificationBroker = notificationBroker;
        _rateLimiter = rateLimiter;
    }

    public RelayOpsSnapshot Capture() => new(
        ActivePipeCount: _pipeBroker.ActivePipeCount,
        PendingPipeCount: _pipeBroker.PendingPipeCount,
        ActiveSwarmCount: _swarmRegistry.ActiveSwarmCount,
        NotificationSubscriberCount: _notificationBroker.SubscriberCount,
        DroppedLivePushCount: _notificationBroker.DroppedLivePushCount,
        RateLimitedDropCount: _rateLimiter.RateLimitedDropCount);
}
