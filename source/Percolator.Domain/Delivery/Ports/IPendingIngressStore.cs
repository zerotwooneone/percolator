using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.Ports;

/// <summary>
/// Durable per-owner spool for relayed envelopes received but not yet ingested
/// (DEC-PENDING-INGRESS-SPOOL). Persist-before-ack makes relay redelivery after a
/// crash safe: the dedup key is (OwnerIdentityId, RelayIdentityId, QueueId).
/// </summary>
public interface IPendingIngressStore
{
    /// <summary>
    /// Idempotent insert keyed on (OwnerIdentityId, RelayIdentityId, QueueId). Returns the canonical
    /// stored record — on a dedup hit the pre-existing row with its persisted attempt
    /// count — so callers enforce the retry budget against stored state, not the
    /// redelivered envelope.
    /// </summary>
    Task<PendingIngressRecord> UpsertAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        DeviceId recipientDeviceId,
        QueuedMailboxEnvelope envelope,
        CancellationToken ct = default);

    /// <summary>
    /// Single-row existence/read check by the (OwnerIdentityId, RelayIdentityId, QueueId)
    /// dedup key. Null when the row was already resolved — used to re-verify a snapshotted
    /// record inside the pending-ingress processing gate.
    /// </summary>
    Task<PendingIngressRecord?> GetAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        MailboxQueueId queueId,
        CancellationToken ct = default);

    /// <summary>All spooled records for an (owner, relay, device) target in receive order.</summary>
    Task<IReadOnlyList<PendingIngressRecord>> ListByTargetAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        DeviceId recipientDeviceId,
        CancellationToken ct = default);

    /// <summary>
    /// Removes the row if present, zeroizing the persisted ciphertext copy first.
    /// No-op when the row is absent.
    /// </summary>
    Task DeleteAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        MailboxQueueId queueId,
        CancellationToken ct = default);

    /// <summary>
    /// Increments the attempt counter and stores the latest transient error.
    /// No-op when the row is absent (concurrently resolved).
    /// </summary>
    Task RecordTransientFailureAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        MailboxQueueId queueId,
        DomainError error,
        CancellationToken ct = default);
}
