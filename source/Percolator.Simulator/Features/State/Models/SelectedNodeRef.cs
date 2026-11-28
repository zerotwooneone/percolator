namespace Percolator.Simulator.Features.State.Models;

using Percolator.Simulator.Features.Topology;

public enum SimulatedNodeKind
{
    Exchange,
    Persona
}

public readonly record struct SelectedNodeRef(SimulatedNodeId NodeId, SimulatedNodeKind Kind);
