// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.
namespace Percolator.Simulator.Features.State;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using ObservableCollections;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.State.Models;
using Percolator.Simulator.Features.Topology;
using R3;

public interface ISimulatorTopologyStateService : IDisposable
{
    IReadOnlyObservableList<ExchangeSummary> Exchanges { get; }
    IReadOnlyObservableList<PersonaSummary> Personas { get; }
    ReadOnlyReactiveProperty<SelectedNodeRef?> SelectedNode { get; }
    ReadOnlyReactiveProperty<bool> IsBusy { get; }

    Task<SimulatedNodeId> SpawnExchangeAsync(
        string displayName,
        int? preferredPort = null,
        RelayHostingPolicy? initialPolicy = null,
        bool listenOnLan = false,
        string? advertisedHost = null,
        CancellationToken ct = default);
    Task<SimulatedNodeId> SpawnPersonaAsync(string displayName, RelayEndpoint? initialRelay = null, CancellationToken ct = default);
    Task RemoveNodeAsync(SimulatedNodeId id, CancellationToken ct = default);
    void SelectNode(SelectedNodeRef? nodeRef);
    void UpdatePersonaProfile(SimulatedNodeId id, string displayName, byte[] identiconPng);
    Task ResetEnvironmentAsync(CancellationToken ct = default);

    bool TryGetPersonaFacade(SimulatedNodeId id, [NotNullWhen(true)] out IPersonaNodeFacade? facade);
    bool TryGetExchangeFacade(SimulatedNodeId id, [NotNullWhen(true)] out IExchangeNodeFacade? facade);
}
