using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Application.Delivery.Ports;

/// <summary>
/// Lightweight TCP connect probe used to pre-filter candidate ports before the
/// expensive gRPC + proof-of-possession verification in
/// <see cref="IRelayEndpointScanWorkflow"/>. Implementations must apply a short
/// per-port timeout (on the order of hundreds of ms) so a closed/filtered port
/// fails fast without stalling a 100-port sweep.
/// </summary>
public interface IRelayPortProbe
{
    /// <summary>True when a TCP connection to <paramref name="host"/>:<paramref name="port"/> succeeds.</summary>
    Task<bool> IsOpenAsync(RelayHost host, int port, CancellationToken ct = default);
}
