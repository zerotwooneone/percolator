namespace Percolator.Application.Hosting;

/// <summary>
/// Read-only ops-telemetry port: a point-in-time <see cref="RelayOpsSnapshot"/>
/// over in-memory atomic counters only — never per-identity, per-mailbox,
/// per-swarm, or per-IP data, and never a query against hot tables.
/// </summary>
public interface IRelayOpsSnapshot
{
    RelayOpsSnapshot Capture();
}
