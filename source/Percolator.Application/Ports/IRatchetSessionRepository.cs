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

    /// <summary>
    /// Persists the record under its own key tuple — the record carries
    /// <see cref="DirectRatchetSessionRecord.RelayIdentityId"/>, so callers cannot
    /// accidentally save under a mismatched key.
    /// </summary>
    Task SaveRecordAsync(DirectRatchetSessionRecord record, CancellationToken ct = default);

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
    /// Read-only existence check — returning a bool rather than a detached mutable
    /// <see cref="DirectRatchetSession"/> keeps callers from mutating a session that
    /// will never be persisted back through the record.
    /// </summary>
    Task<bool> HasActiveSessionAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);
}
