using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Hosting;
using Percolator.Domain.Common;
using Percolator.Relay.Adapters.Hosting;

namespace Percolator.Relay.Application.Serve;

/// <summary>
/// Relay-local lifecycle step (§2.2): starts the Generic Host that runs the
/// pruner <c>IHostedService</c>s via <see cref="IHostLifetimePort"/> and pushes
/// a stoppable handle so rollback/shutdown stops the host. Runs before the
/// STUN and transport steps so hosted pruners are already up when traffic
/// starts — and after <c>ApplyMigrationsStep</c> so they never touch an
/// unmigrated schema.
/// </summary>
internal sealed class StartHostedServicesStep : IRelayLifecycleStep
{
    private readonly IHostLifetimePort _hostLifetime;

    public StartHostedServicesStep(IHostLifetimePort hostLifetime)
    {
        ArgumentNullException.ThrowIfNull(hostLifetime);
        _hostLifetime = hostLifetime;
    }

    public string Name => "StartHostedServices";

    public async Task<DomainResult> ExecuteAsync(
        RelayLifecycleContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        await _hostLifetime.StartAsync(ct).ConfigureAwait(false);
        context.StartedComponents.Push(new HostLifetimeHandle(_hostLifetime));
        return DomainResult.Success();
    }

    private sealed class HostLifetimeHandle : ILifecycleHandle
    {
        private readonly IHostLifetimePort _port;

        public HostLifetimeHandle(IHostLifetimePort port)
        {
            _port = port;
        }

        public Task StopAsync(CancellationToken ct = default) => _port.StopAsync(ct);
    }
}
