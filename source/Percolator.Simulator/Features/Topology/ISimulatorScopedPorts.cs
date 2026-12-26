namespace Percolator.Simulator.Features.Topology;

/// <summary>
/// Gated view of a persona's scoped service container: only driving-port and query-port
/// interfaces may be resolved. <see cref="SimulatedPersonaHost"/> enforces the boundary so
/// simulator code cannot reach infrastructure types, the ingress pipeline, or the service
/// provider itself.
/// </summary>
internal interface ISimulatorScopedPorts
{
    T Resolve<T>() where T : class;
}
