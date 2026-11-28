using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Ports;
using Percolator.Simulator.Features.Logging;
using Percolator.Simulator.Features.RichChatAndProfiles;
using Percolator.Simulator.Features.RelayedChat;
using Percolator.Simulator.Features.Shell;

namespace Percolator.Simulator.Features.Topology;

internal sealed class SimulatedNodeFactory : ISimulatedNodeFactory
{
    private readonly ISimulatorLogSink _logSink;
    private readonly IVirtualClockStateService _virtualClock;
    private readonly IPortReservationService _portReservationService;
    private int _relayCounter;

    public SimulatedNodeFactory(
        ISimulatorLogSink logSink,
        IVirtualClockStateService virtualClock,
        IPortReservationService portReservationService)
    {
        _logSink = logSink ?? throw new ArgumentNullException(nameof(logSink));
        _virtualClock = virtualClock ?? throw new ArgumentNullException(nameof(virtualClock));
        _portReservationService = portReservationService ?? throw new ArgumentNullException(nameof(portReservationService));
    }

    public async Task<ISimulatedPersonaHost> CreatePersonaHostAsync(string? displayName = null, CancellationToken ct = default)
    {
        var nodeId = SimulatedNodeId.CreateNew();
        var name = string.IsNullOrWhiteSpace(displayName) ? WordPairNameGenerator.Generate() : displayName.Trim();
        var seed = (uint)Random.Shared.Next();
        var identiconBytes = IdenticonGenerator.CreatePng(seed);
        var host = new SimulatedPersonaHost(nodeId, name, identiconBytes, _logSink, _virtualClock);
        await host.StartAsync(ct);
        return host;
    }

    public async Task<ISimulatedRelayHost> CreateRelayHostAsync(string? displayName = null, CancellationToken ct = default)
    {
        var nodeId = SimulatedNodeId.CreateNew();
        var counter = Interlocked.Increment(ref _relayCounter);
        var name = string.IsNullOrWhiteSpace(displayName) ? $"Relay-{counter}" : displayName.Trim();
        var port = _portReservationService.AllocateAvailablePort();

        var host = new SimulatedRelayHost(nodeId, name, port, _logSink, _virtualClock, _portReservationService);
        await host.StartAsync(ct);
        return host;
    }
}
