using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

public interface IRatchetSessionRepository
{
    Task<DirectRatchetSession?> GetSessionAsync(
        PublicIdentityId ownerId,
        DeviceId senderDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        CancellationToken ct = default);

    Task SaveSessionAsync(DirectRatchetSession session, CancellationToken ct = default);

    /// <summary>
    /// Deletes the session for a specific (owner, owner-device, peer, peer-device) tuple.
    /// Used for stale-device healing: a registration-id mismatch means the remote device
    /// re-registered, so the prior session state is worthless and a fresh handshake is required.
    /// </summary>
    Task DeleteSessionAsync(
        PublicIdentityId ownerId,
        DeviceId senderDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        CancellationToken ct = default);
}
