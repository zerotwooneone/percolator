using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Delivery;

/// <summary>Progress snapshot of an endpoint scan — PortsProbed of PortsTotal so far,
/// the most recently discovered open port, and the port that passed PoP verification.</summary>
public sealed record RelayScanProgress(int PortsProbed, int PortsTotal, int? OpenPort, int? VerifiedPort);

/// <summary>
/// Consent-gated canonical-port scan: sweeps <see cref="PortRange.DefaultDynamicRange"/>
/// on a portless relay host, TCP-probing first and running the gRPC PoP identity check
/// (<see cref="Ports.IRelayMailboxProvisioner.ProbeRelayIdentityAsync"/>) only on ports
/// that accept connections. The first verified relay wins.
/// </summary>
public interface IRelayEndpointScanWorkflow
{
    /// <summary>
    /// Scans <paramref name="range"/> on <paramref name="host"/>; returns the verified
    /// endpoint or <c>NO_RELAY_FOUND</c> when every open port rejects the PoP probe or
    /// no port accepts TCP. Honors <paramref name="ct"/> at every await.
    /// <paramref name="progress"/> is optional — pass null for a headless scan.
    /// </summary>
    Task<DomainResult<RelayEndpoint>> ScanAsync(
        RelayHost host,
        PortRange range,
        IProgress<RelayScanProgress>? progress,
        CancellationToken ct);
}
