using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Application.Delivery.Ports;

/// <summary>
/// Drain-time dispatch of persisted outbox jobs onto the relay transport.
/// Implemented by Infrastructure; multi-device 1:1 fan-out is atomic per recipient account.
/// </summary>
public interface ITransportDispatcher
{
    /// <summary>
    /// Dispatches a single outbox job — a group broadcast (MRM) or any non-fan-out payload.
    /// </summary>
    ValueTask<DomainResult> SendAsync(OutboxJob job, CancellationToken ct = default);

    /// <summary>
    /// Atomically dispatches a batch of per-device 1:1 jobs sharing the same
    /// (owner, recipient, relay) — one envelope per recipient device. The returned
    /// <see cref="MismatchedDeviceSet"/> is non-null when the relay rejected the batch for a
    /// device-set mismatch (zero partial writes); <c>null</c> means every device accepted.
    /// </summary>
    ValueTask<DomainResult<MismatchedDeviceSet?>> SendMultiDeviceAsync(
        IReadOnlyList<OutboxJob> deviceJobs,
        CancellationToken ct = default);

    /// <summary>
    /// Dispatches a multi-recipient group broadcast (MRM) and returns per-recipient
    /// mismatches (zero partial writes) plus any unregistered/deleted accounts (<c>uuids404</c>).
    /// </summary>
    ValueTask<DomainResult<MultiRecipientEnqueueOutcome>> SendGroupAsync(
        OutboxJob job,
        CancellationToken ct = default);
}
