using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

/// <summary>
/// Persists <see cref="DirectRatchetSession"/>s keyed by
/// (owner, owner-device, peer, peer-device, relay). Sessions are per-relay: the same peer
/// device pair maintains independent sessions on each relay, while sessions on one relay
/// are shared between the 1:1 channel and same-relay group co-member traffic.
/// </summary>
public interface IRatchetSessionRepository
{
    Task<DirectRatchetSession?> GetSessionAsync(
        PublicIdentityId ownerId,
        DeviceId senderDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct = default);

    Task SaveSessionAsync(DirectRatchetSession session, RelayEndpoint relayEndpoint, CancellationToken ct = default);

    /// <summary>
    /// Deletes the session for a specific (owner, owner-device, peer, peer-device, relay) tuple.
    /// Used for stale-device healing: a registration-id mismatch means the remote device
    /// re-registered, so the prior session state is worthless and a fresh handshake is required.
    /// </summary>
    Task DeleteSessionAsync(
        PublicIdentityId ownerId,
        DeviceId senderDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct = default);
}
