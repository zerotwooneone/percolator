using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

/// <summary>
/// Persists <see cref="DirectRatchetSessionRecord"/>s — each a single atomic
/// libsignal <c>RecordStructure</c> (active session + newest-first archive + Tahini
/// state) keyed by (owner, owner-device, peer, peer-device, relay-identity). Sessions
/// are per-relay: the same peer device pair maintains independent records on each relay,
/// while records on one relay are shared between the 1:1 channel and same-relay group
/// co-member traffic.
/// </summary>
public interface IRatchetSessionRepository
{
    Task<DirectRatchetSessionRecord?> GetRecordAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);

    Task SaveRecordAsync(DirectRatchetSessionRecord record, PublicIdentityId relayIdentityId, CancellationToken ct = default);

    /// <summary>
    /// Deletes the record for a specific (owner, owner-device, peer, peer-device, relay-identity)
    /// tuple, zeroizing stored record bytes first. Used for stale-device healing: a
    /// registration-id mismatch means the remote device re-registered, so prior session
    /// state is worthless and a fresh handshake is required.
    /// </summary>
    Task DeleteRecordAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);

    /// <summary>
    /// Read-only active-session check without the caller owning record lifecycle —
    /// <see cref="GroupKeyDistributionService"/> only needs to know whether a session exists.
    /// </summary>
    Task<DirectRatchetSession?> GetActiveSessionAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);
}
