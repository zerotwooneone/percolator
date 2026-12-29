using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;

namespace Percolator.Relay.Adapters.Hosting;

/// <summary>
/// <see cref="IHostLifetimePort"/> over the Generic Host <see cref="IHost"/>
/// that hosts the pruner <c>IHostedService</c>s (§1.3, §5.1). Pure delegation —
/// no lifecycle logic of its own.
/// </summary>
internal sealed class GenericHostLifetimeAdapter : IHostLifetimePort
{
    private readonly IHost _host;

    public GenericHostLifetimeAdapter(IHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    public Task StartAsync(CancellationToken ct = default) => _host.StartAsync(ct);

    public Task StopAsync(CancellationToken ct = default) => _host.StopAsync(ct);
}
