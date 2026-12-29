namespace Percolator.Application.Hosting;

using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Ports;
using Percolator.Domain.Common;

/// <summary>
/// Drives the gRPC listener via <see cref="IPeerTransportServer.StartAsync"/>
/// verbatim — <c>preferredPort</c> may be null/ephemeral for
/// harnesses and the embedded exchange; the non-ephemeral-port requirement
/// lives in the host's config boundary, not here. Pushes a stoppable handle.
/// </summary>
public sealed class StartTransportStep : IRelayLifecycleStep
{
    private readonly IPeerTransportServer _transport;
    private readonly IPAddress _bindAddress;
    private readonly PortNumber? _preferredPort;

    public StartTransportStep(
        IPeerTransportServer transport,
        IPAddress bindAddress,
        PortNumber? preferredPort)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(bindAddress);
        _transport = transport;
        _bindAddress = bindAddress;
        _preferredPort = preferredPort;
    }

    public string Name => "StartTransport";

    public async Task<DomainResult> ExecuteAsync(
        RelayLifecycleContext context,
        CancellationToken ct = default)
    {
        await _transport.StartAsync(_bindAddress, _preferredPort, ct).ConfigureAwait(false);
        context.StartedComponents.Push(new TransportHandle(_transport));
        return DomainResult.Success();
    }

    private sealed class TransportHandle : ILifecycleHandle
    {
        private readonly IPeerTransportServer _server;

        public TransportHandle(IPeerTransportServer server)
        {
            _server = server;
        }

        public Task StopAsync(CancellationToken ct = default) => _server.StopAsync(ct);
    }
}
