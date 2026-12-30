using Percolator.Apps.FileTransfer.Domain.SwarmCoordination;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Apps.FileTransfer.Ports;

public interface IDistributedTrackerPort
{
    ValueTask<DomainResult<SwarmAnnounceResult>> AnnounceAsync(
        SwarmRendezvousId rendezvousId,
        EphemeralSwarmPeerId ephemeralPeerId,
        SwarmPeerRole role,
        RelayEndpoint relayEndpoint,
        RelayTransferCredential transferCredential,
        CancellationToken ct = default);

    ValueTask<DomainResult> UnregisterAsync(
        SwarmRendezvousId rendezvousId,
        EphemeralSwarmPeerId ephemeralPeerId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct = default);
}
