using System.Threading;
using System.Threading.Tasks;

namespace Percolator.Relay.Adapters.Hosting;

/// <summary>
/// Relay-local lifecycle port over the Generic Host that runs the pruner
/// <c>IHostedService</c>s (§2.2). Stays relay-local because it is
/// Generic-Host-specific — shared hosts realize their own equivalents.
/// </summary>
internal interface IHostLifetimePort
{
    Task StartAsync(CancellationToken ct = default);

    Task StopAsync(CancellationToken ct = default);
}
