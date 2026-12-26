// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.
namespace Percolator.Simulator.Features.State;

using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Simulator.Features.Logging;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.RelayedChat;
using Percolator.Simulator.Features.State.Models;
using Percolator.Simulator.Features.Topology;
using R3;

public sealed class SimulatorTopologyStateService : ISimulatorTopologyStateService
{
    private readonly ISimulatedNodeFactory _nodeFactory;
    private readonly IPortReservationService? _portReservationService;
    private readonly ISimulatorLogSink? _logSink;
    private readonly ObservableList<ExchangeSummary> _exchanges = new();
    private readonly ObservableList<PersonaSummary> _personas = new();
    private readonly ReactiveProperty<SelectedNodeRef?> _selectedNode = new(null);
    private readonly ReactiveProperty<bool> _isBusy = new(false);
    private int _busyCount;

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

    internal SimulatorTopologyStateService(
        ISimulatedNodeFactory nodeFactory,
        IPortReservationService? portReservationService = null,
        ISimulatorLogSink? logSink = null)
    {
        _nodeFactory = nodeFactory ?? throw new ArgumentNullException(nameof(nodeFactory));
        _portReservationService = portReservationService;
        _logSink = logSink;
    }

    /// <summary>
    /// Per-node reactive refresh pump: a bounded drop-write signal channel + a single
    /// background reader, so bursts of state events coalesce into one trailing refresh
    /// instead of queueing an unbounded Task.Run per event.
    /// </summary>
    internal sealed class CoalescingNodeRefreshLoop : IDisposable
    {
        private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _runTask;

        public CoalescingNodeRefreshLoop(Func<CancellationToken, Task> refresh, Action<Exception> onError)
        {
            _runTask = RunAsync(refresh, onError);
        }

        public void RequestRefresh() => _signal.Writer.TryWrite(true);

        /// <summary>Completes when the refresh loop has fully exited (tests may await it after Dispose).</summary>
        internal Task Completion => _runTask;

        private async Task RunAsync(Func<CancellationToken, Task> refresh, Action<Exception> onError)
        {
            try
            {
                while (await _signal.Reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false))
                {
                    while (_signal.Reader.TryRead(out _))
                    {
                    }

                    try
                    {
                        await refresh(_cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        onError(ex);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _signal.Writer.TryComplete();

            // Defer _cts.Dispose() until RunAsync has fully exited: an in-flight
            // WaitToReadAsync/refresh may still read _cts.Token, and disposing the
            // source first turns that into ObjectDisposedException. The continuation
            // also observes the task so its completion is not unobserved.
            _ = _runTask.ContinueWith(
                static (t, state) =>
                {
                    _ = t.Exception;
                    ((CancellationTokenSource)state!).Dispose();
                },
                _cts,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private void EnterBusy()
    {
        _isBusy.Value = Interlocked.Increment(ref _busyCount) > 0;
    }

    private void ExitBusy()
    {
        _isBusy.Value = Interlocked.Decrement(ref _busyCount) > 0;
    }

    public async Task<SimulatedNodeId> SpawnExchangeAsync(
        string displayName,
        int? preferredPort = null,
        RelayHostingPolicy? initialPolicy = null,
        bool listenOnLan = false,
        string? advertisedHost = null,
        CancellationToken ct = default)
    {
        EnterBusy();
        try
        {
            var host = await _nodeFactory.CreateRelayHostAsync(
                displayName,
                preferredPort,
                listenOnLan,
                advertisedHost,
                ct).ConfigureAwait(false);
            if (initialPolicy != null)
            {
                host.Policy = initialPolicy;
            }

            var facade = new ExchangeNodeFacade(host);
            var nodeId = host.Id;

            _relayHosts[nodeId] = host;
            _exchangeFacades[nodeId] = facade;

            var summary = await CreateExchangeSummaryAsync(host, facade, ct).ConfigureAwait(false);
            lock (_lock)
            {
                _exchanges.Add(summary);
            }

            // Bind reactive state tracking out of lock: one coalescing refresh pump per node.
            var composite = new CompositeDisposable();
            var refreshLoop = new CoalescingNodeRefreshLoop(
                c => RefreshExchangeSummaryAsync(nodeId, c),
                ex => _logSink?.Log(new SimulatorLogEntry(
                    DateTimeOffset.UtcNow, LogLevel.Warning, displayName, nodeId, "TopologyRefresh",
                    $"Exchange summary refresh failed: {ex.Message}")));
            composite.Add(refreshLoop);
            composite.Add(host.IsOnline.Subscribe(_ => refreshLoop.RequestRefresh()));
            composite.Add(facade.Events.Subscribe(_ => refreshLoop.RequestRefresh()));
            _nodeSubscriptions[nodeId] = composite;

            // Auto-select if first node
            if (_selectedNode.Value == null)
            {
                _selectedNode.Value = new SelectedNodeRef(nodeId, SimulatedNodeKind.Exchange);
            }

            return nodeId;
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task<SimulatedNodeId> SpawnPersonaAsync(
        string displayName,
        RelayEndpoint? initialRelay = null,
        CancellationToken ct = default)
    {
        EnterBusy();
        try
        {
            var host = await _nodeFactory.CreatePersonaHostAsync(displayName, ct).ConfigureAwait(false);
            var facade = new PersonaNodeFacade(host);
            var nodeId = host.Id;

            _personaHosts[nodeId] = host;
            _personaFacades[nodeId] = facade;

            if (initialRelay != null)
            {
                var linkResult = await facade.LinkExchangeAsync(initialRelay, ct).ConfigureAwait(false);
                if (linkResult.IsFailure)
                {
                    _personaHosts.TryRemove(nodeId, out _);
                    _personaFacades.TryRemove(nodeId, out _);
                    await host.DisposeAsync().ConfigureAwait(false);
                    throw new InvalidOperationException(
                        $"Failed to link persona '{displayName}' to exchange {initialRelay}: {linkResult.Error.Code} - {linkResult.Error.Description}");
                }
            }

            var summary = await CreatePersonaSummaryAsync(host, facade, ct).ConfigureAwait(false);
            lock (_lock)
            {
                _personas.Add(summary);
            }

            var composite = new CompositeDisposable();
            var refreshLoop = new CoalescingNodeRefreshLoop(
                c => RefreshPersonaSummaryAsync(nodeId, c),
                ex => _logSink?.Log(new SimulatorLogEntry(
                    DateTimeOffset.UtcNow, LogLevel.Warning, displayName, nodeId, "TopologyRefresh",
                    $"Persona summary refresh failed: {ex.Message}")));
            composite.Add(refreshLoop);
            composite.Add(host.IsListening.Subscribe(_ => refreshLoop.RequestRefresh()));
            composite.Add(facade.Events.Subscribe(_ => refreshLoop.RequestRefresh()));
            _nodeSubscriptions[nodeId] = composite;

            if (_selectedNode.Value == null)
            {
                _selectedNode.Value = new SelectedNodeRef(nodeId, SimulatedNodeKind.Persona);
            }

            return nodeId;
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task RemoveNodeAsync(SimulatedNodeId id, CancellationToken ct = default)
    {
        EnterBusy();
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
            ExitBusy();
        }
    }

    public void SelectNode(SelectedNodeRef? nodeRef)
    {
        _selectedNode.Value = nodeRef;
    }

    public void UpdatePersonaProfile(SimulatedNodeId id, string displayName, byte[] identiconPng)
    {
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
                var current = _personas[idx];
                _personas[idx] = new PersonaSummary(
                    current.NodeId,
                    current.PublicIdentityId,
                    displayName,
                    identiconPng,
                    current.ShortIdentityHex,
                    current.IsDrainActive,
                    current.LinkedExchangeCount,
                    current.PendingRequestCount,
                    current.UnreadMessageCount);
            }
        }
    }

    public async Task ResetEnvironmentAsync(CancellationToken ct = default)
    {
        EnterBusy();
        try
        {
            _selectedNode.Value = null;

            foreach (var kvp in _nodeSubscriptions)
            {
                kvp.Value.Dispose();
            }
            _nodeSubscriptions.Clear();

            foreach (var persona in _personaHosts.Values)
            {
                try
                {
                    await persona.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logSink?.Log(new SimulatorLogEntry(
                        DateTimeOffset.UtcNow, LogLevel.Warning, persona.DisplayName, persona.Id,
                        "TopologyReset", $"Error disposing node during reset: {ex.Message}"));
                }
            }
            _personaHosts.Clear();
            _personaFacades.Clear();

            foreach (var relay in _relayHosts.Values)
            {
                try
                {
                    await relay.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logSink?.Log(new SimulatorLogEntry(
                        DateTimeOffset.UtcNow, LogLevel.Warning, relay.DisplayName, relay.Id,
                        "TopologyReset", $"Error disposing node during reset: {ex.Message}"));
                }
            }
            _relayHosts.Clear();
            _exchangeFacades.Clear();

            (_portReservationService as ISimulatedPortReservationService)?.Reset();

            lock (_lock)
            {
                _personas.Clear();
                _exchanges.Clear();
            }
        }
        finally
        {
            ExitBusy();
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

    private static async Task<ExchangeSummary> CreateExchangeSummaryAsync(
        ISimulatedRelayHost host,
        IExchangeNodeFacade facade,
        CancellationToken ct)
    {
        var mailboxes = await facade.GetMailboxQueuesAsync(ct).ConfigureAwait(false);
        var pending = await facade.GetPendingRegistrationsAsync(ct).ConfigureAwait(false);

        return new ExchangeSummary(
            host.Id,
            host.RelayIdentityId,
            host.DisplayName,
            host.Endpoint.ToString(),
            host.Endpoint,
            host.BoundPort,
            host.IsOnline.CurrentValue,
            host.Policy.RegistrationStrategy,
            host.TotalHeldEnvelopeCount,
            mailboxes.Count,
            pending.Count);
    }

    private static async Task<PersonaSummary> CreatePersonaSummaryAsync(
        ISimulatedPersonaHost host,
        IPersonaNodeFacade facade,
        CancellationToken ct)
    {
        var exchanges = await facade.GetLinkedExchangesAsync(ct).ConfigureAwait(false);
        var pending = await facade.GetPendingInboundRequestsAsync(ct).ConfigureAwait(false);
        var conversations = await facade.GetConversationsAsync(ct).ConfigureAwait(false);

        var hex = Convert.ToHexString(host.IdentityPublicKey.Span);
        var shortHex = hex.Length >= 8 ? hex[..8] : hex;
        var unread = conversations.Sum(c => c.UnreadCount);

        return new PersonaSummary(
            host.Id,
            host.PublicIdentityId,
            host.DisplayName,
            host.IdenticonPng,
            shortHex,
            host.IsListening.CurrentValue,
            exchanges.Count,
            pending.Count,
            unread);
    }

    private async Task RefreshExchangeSummaryAsync(SimulatedNodeId id, CancellationToken ct = default)
    {
        if (!_relayHosts.TryGetValue(id, out var host) || !_exchangeFacades.TryGetValue(id, out var facade)) return;
        try
        {
            var summary = await CreateExchangeSummaryAsync(host, facade, ct).ConfigureAwait(false);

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
        catch (Exception) when (_disposed || !_relayHosts.ContainsKey(id))
        {
            // Node removed or disposed concurrently
        }
    }

    private async Task RefreshPersonaSummaryAsync(SimulatedNodeId id, CancellationToken ct = default)
    {
        if (!_personaHosts.TryGetValue(id, out var host) || !_personaFacades.TryGetValue(id, out var facade)) return;
        try
        {
            var summary = await CreatePersonaSummaryAsync(host, facade, ct).ConfigureAwait(false);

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
        catch (Exception) when (_disposed || !_personaHosts.ContainsKey(id))
        {
            // Node removed or disposed concurrently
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
