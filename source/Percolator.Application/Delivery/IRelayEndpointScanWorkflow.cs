using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Delivery;

/// <summary>Progress snapshot of an endpoint scan — PortsProbed of PortsTotal so far,
/// the most recently discovered open port, and the port that passed PoP verification.</summary>
public sealed record RelayScanProgress(int PortsProbed, int PortsTotal, int? OpenPort, int? VerifiedPort);

/// <summary>
/// A relay verified during a scan: the endpoint it answered on plus the
/// <see cref="PublicIdentityId"/> derived from its proved signing key — the same
/// identity a subsequent link would pin, so the user picks a verifiable target.
/// </summary>
public sealed record RelayScanCandidate(RelayEndpoint Endpoint, PublicIdentityId RelayIdentityId);

/// <summary>
/// Consent-gated endpoint scan: sweeps <see cref="PortRange.DefaultDynamicRange"/>
/// on a portless relay host, TCP-probing first and running the gRPC PoP identity check
/// (<see cref="Ports.IRelayMailboxProvisioner.ProbeRelayIdentityAsync"/>) only on ports
/// that accept connections. Returns every verified relay — the caller presents the
/// candidates and the user picks; the scan never picks for them.
/// </summary>
public interface IRelayEndpointScanWorkflow
{
    /// <summary>
    /// Scans <paramref name="range"/> on <paramref name="host"/>; returns all verified
    /// candidates (ascending port order) or <c>NO_RELAY_FOUND</c> when every open port
    /// rejects the PoP probe or no port accepts TCP. Honors <paramref name="ct"/> at
    /// every await. <paramref name="progress"/> is optional — pass null for a headless scan.
    /// </summary>
    Task<DomainResult<IReadOnlyList<RelayScanCandidate>>> ScanAsync(
        RelayHost host,
        PortRange range,
        IProgress<RelayScanProgress>? progress,
        CancellationToken ct);
}
