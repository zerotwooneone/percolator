namespace Percolator.Application.Hosting;

/// <summary>
/// Strictly coarse aggregate ops snapshot of a running relay host. The privacy
/// invariant is enforced at the type level: this contract permits only
/// host-wide aggregate counters — no per-identity, per-mailbox, per-swarm, or
/// per-IP fields may exist here.
/// </summary>
/// <param name="ActivePipeCount">Transfer pipes currently streaming (gauge).</param>
/// <param name="PendingPipeCount">Transfer pipes accepted but not yet streaming (gauge).</param>
/// <param name="ActiveSwarmCount">Swarms currently tracked (gauge).</param>
/// <param name="NotificationSubscriberCount">Live mailbox-push subscribers currently attached (gauge).</param>
/// <param name="QueuedEnvelopeTotal">Envelopes queued across all mailboxes (gauge).</param>
/// <param name="DroppedLivePushCount">Live pushes dropped on bounded subscriber channels (cumulative).</param>
/// <param name="RateLimitedDropCount">Requests dropped by the authenticated-member rate limiter (cumulative).</param>
/// <param name="DbPoolWaitCount">Times a caller had to wait for a pooled database connection (cumulative).</param>
public sealed record RelayOpsSnapshot(
    int ActivePipeCount,
    int PendingPipeCount,
    int ActiveSwarmCount,
    int NotificationSubscriberCount,
    long QueuedEnvelopeTotal,
    long DroppedLivePushCount,
    long RateLimitedDropCount,
    long DbPoolWaitCount);
