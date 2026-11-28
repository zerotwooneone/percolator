// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.
namespace Percolator.Simulator.Features.State;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ObservableCollections;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.RelayedChat;
using Percolator.Simulator.Features.State.Models;
using Percolator.Simulator.Features.Topology;
using R3;

public sealed class SimulatorTopologyStateService : ISimulatorTopologyStateService
{
    private readonly ISimulatedNodeFactory _nodeFactory;
    private readonly ObservableList<ExchangeSummary> _exchanges = new();
    private readonly ObservableList<PersonaSummary> _personas = new();
    private readonly ReactiveProperty<SelectedNodeRef?> _selectedNode = new(null);
    private readonly ReactiveProperty<bool> _isBusy = new(false);

    private readonly ConcurrentDictionary<SimulatedNodeId, ISimulatedRelayHost> _relayHosts = new();
    private readonly ConcurrentDictionary<SimulatedNodeId, ISimulatedPersonaHost> _personaHosts = new();
    private readonly ConcurrentDictionary<SimulatedNodeId, IExchangeNodeFacade> _exchangeFacades = new();
    private readonly ConcurrentDictionary<SimulatedNodeId, IPersonaNodeFacade> _personaFacades = new();
    private readonly ConcurrentDictionary<SimulatedNodeId, IDisposable> _nodeSubscriptions = new();

    private readonly object _lock = new();
    private bool _disposed;

    public IReadOnlyObservableList<ExchangeSummary> Exchanges => _exchanges;
    public IReadOnlyObservableList<PersonaSummary> Personas => _personas;
    public ReadOnlyReactiveProperty<SelectedNodeRef?> SelectedNode => _selectedNode;
    public ReadOnlyReactiveProperty<bool> IsBusy => _isBusy;

    internal SimulatorTopologyStateService(ISimulatedNodeFactory nodeFactory)
    {
        _nodeFactory = nodeFactory ?? throw new ArgumentNullException(nameof(nodeFactory));
    }

    public async Task<SimulatedNodeId> SpawnExchangeAsync(
        string displayName,
        int? preferredPort = null,
        RelayHostingPolicy? initialPolicy = null,
        CancellationToken ct = default)
    {
        _isBusy.Value = true;
        try
        {
            var host = await _nodeFactory.CreateRelayHostAsync(displayName, ct).ConfigureAwait(false);
            if (initialPolicy != null)
            {
                host.Policy = initialPolicy;
            }

            var facade = new ExchangeNodeFacade(host);
            var nodeId = host.Id;

            _relayHosts[nodeId] = host;
            _exchangeFacades[nodeId] = facade;

            var summary = CreateExchangeSummary(host);
            lock (_lock)
            {
                _exchanges.Add(summary);
            }

            // Bind reactive state tracking out of lock
            var sub = host.IsOnline.Subscribe(_ => RefreshExchangeSummary(nodeId));
            _nodeSubscriptions[nodeId] = sub;

            // Auto-select if first node
            if (_selectedNode.Value == null)
            {
                _selectedNode.Value = new SelectedNodeRef(nodeId, SimulatedNodeKind.Exchange);
            }

            return nodeId;
        }
        finally
        {
            _isBusy.Value = false;
        }
    }

    public async Task<SimulatedNodeId> SpawnPersonaAsync(
        string displayName,
        RelayEndpoint? initialRelay = null,
        CancellationToken ct = default)
    {
        _isBusy.Value = true;
        try
        {
            var host = await _nodeFactory.CreatePersonaHostAsync(displayName, ct).ConfigureAwait(false);
            var facade = new PersonaNodeFacade(host);
            var nodeId = host.Id;

            _personaHosts[nodeId] = host;
            _personaFacades[nodeId] = facade;

            if (initialRelay != null)
            {
                await facade.LinkExchangeAsync(initialRelay, ct).ConfigureAwait(false);
            }

            var summary = await CreatePersonaSummaryAsync(host, facade, ct).ConfigureAwait(false);
            lock (_lock)
            {
                _personas.Add(summary);
            }

            var sub = host.IsListening.Subscribe(isListening =>
            {
                Task.Run(async () => await RefreshPersonaSummaryAsync(nodeId).ConfigureAwait(false));
            });
            _nodeSubscriptions[nodeId] = sub;

            if (_selectedNode.Value == null)
            {
                _selectedNode.Value = new SelectedNodeRef(nodeId, SimulatedNodeKind.Persona);
            }

            return nodeId;
        }
        finally
        {
            _isBusy.Value = false;
        }
    }

    public async Task RemoveNodeAsync(SimulatedNodeId id, CancellationToken ct = default)
    {
        _isBusy.Value = true;
        try
        {
            if (_nodeSubscriptions.TryRemove(id, out var sub))
            {
                sub.Dispose();
            }

            bool wasSelected = _selectedNode.Value?.NodeId == id;

            if (_relayHosts.TryRemove(id, out var relayHost))
            {
                _exchangeFacades.TryRemove(id, out _);
                await relayHost.DisposeAsync().ConfigureAwait(false);

                lock (_lock)
                {
                    var existing = _exchanges.FirstOrDefault(e => e.NodeId == id);
                    if (existing != null)
                    {
                        _exchanges.Remove(existing);
                    }
                }
            }
            else if (_personaHosts.TryRemove(id, out var personaHost))
            {
                _personaFacades.TryRemove(id, out _);
                await personaHost.DisposeAsync().ConfigureAwait(false);

                lock (_lock)
                {
                    var existing = _personas.FirstOrDefault(p => p.NodeId == id);
                    if (existing != null)
                    {
                        _personas.Remove(existing);
                    }
                }
            }

            if (wasSelected)
            {
                // Fall back to first available node or null
                SelectedNodeRef? nextSelection = null;
                lock (_lock)
                {
                    if (_personas.Count > 0)
                    {
                        nextSelection = new SelectedNodeRef(_personas[0].NodeId, SimulatedNodeKind.Persona);
                    }
                    else if (_exchanges.Count > 0)
                    {
                        nextSelection = new SelectedNodeRef(_exchanges[0].NodeId, SimulatedNodeKind.Exchange);
                    }
                }

                _selectedNode.Value = nextSelection;
            }
        }
        finally
        {
            _isBusy.Value = false;
        }
    }

    public void SelectNode(SelectedNodeRef? nodeRef)
    {
        _selectedNode.Value = nodeRef;
    }

    public async Task ResetEnvironmentAsync(CancellationToken ct = default)
    {
        _isBusy.Value = true;
        try
        {
            _selectedNode.Value = null;

            foreach (var kvp in _nodeSubscriptions)
            {
                kvp.Value.Dispose();
            }
            _nodeSubscriptions.Clear();

            var personaDisposals = _personaHosts.Values.Select(p => p.DisposeAsync().AsTask()).ToList();
            await Task.WhenAll(personaDisposals).ConfigureAwait(false);
            _personaHosts.Clear();
            _personaFacades.Clear();

            var relayDisposals = _relayHosts.Values.Select(r => r.DisposeAsync().AsTask()).ToList();
            await Task.WhenAll(relayDisposals).ConfigureAwait(false);
            _relayHosts.Clear();
            _exchangeFacades.Clear();

            lock (_lock)
            {
                _personas.Clear();
                _exchanges.Clear();
            }
        }
        finally
        {
            _isBusy.Value = false;
        }
    }

    public bool TryGetPersonaFacade(SimulatedNodeId id, [NotNullWhen(true)] out IPersonaNodeFacade? facade)
    {
        return _personaFacades.TryGetValue(id, out facade);
    }

    public bool TryGetExchangeFacade(SimulatedNodeId id, [NotNullWhen(true)] out IExchangeNodeFacade? facade)
    {
        return _exchangeFacades.TryGetValue(id, out facade);
    }

    private static ExchangeSummary CreateExchangeSummary(ISimulatedRelayHost host)
    {
        return new ExchangeSummary(
            host.Id,
            host.RelayIdentityId,
            host.DisplayName,
            host.Endpoint.ToString(),
            host.BoundPort,
            host.IsOnline.CurrentValue,
            host.Policy.RegistrationStrategy,
            host.TotalHeldEnvelopeCount,
            0,
            0);
    }

    private static async Task<PersonaSummary> CreatePersonaSummaryAsync(
        ISimulatedPersonaHost host,
        IPersonaNodeFacade facade,
        CancellationToken ct)
    {
        var exchanges = await facade.GetLinkedExchangesAsync(ct).ConfigureAwait(false);
        var pending = await facade.GetPendingInboundRequestsAsync(ct).ConfigureAwait(false);

        var hex = Convert.ToHexString(host.IdentityPublicKey.Span);
        var shortHex = hex.Length >= 8 ? hex[..8] : hex;

        return new PersonaSummary(
            host.Id,
            host.PublicIdentityId,
            host.DisplayName,
            host.IdenticonPng,
            shortHex,
            host.IsListening.CurrentValue,
            exchanges.Count,
            pending.Count,
            UnreadMessageCount: 0);
    }

    private void RefreshExchangeSummary(SimulatedNodeId id)
    {
        if (!_relayHosts.TryGetValue(id, out var host)) return;
        var summary = CreateExchangeSummary(host);

        lock (_lock)
        {
            var idx = -1;
            for (var i = 0; i < _exchanges.Count; i++)
            {
                if (_exchanges[i].NodeId == id)
                {
                    idx = i;
                    break;
                }
            }

            if (idx >= 0)
            {
                _exchanges[idx] = summary;
            }
        }
    }

    private async Task RefreshPersonaSummaryAsync(SimulatedNodeId id)
    {
        if (!_personaHosts.TryGetValue(id, out var host) || !_personaFacades.TryGetValue(id, out var facade)) return;
        var summary = await CreatePersonaSummaryAsync(host, facade, CancellationToken.None).ConfigureAwait(false);

        lock (_lock)
        {
            var idx = -1;
            for (var i = 0; i < _personas.Count; i++)
            {
                if (_personas[i].NodeId == id)
                {
                    idx = i;
                    break;
                }
            }

            if (idx >= 0)
            {
                _personas[idx] = summary;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        foreach (var sub in _nodeSubscriptions.Values)
        {
            sub.Dispose();
        }
        _nodeSubscriptions.Clear();

        _selectedNode.Dispose();
        _isBusy.Dispose();
    }
}
