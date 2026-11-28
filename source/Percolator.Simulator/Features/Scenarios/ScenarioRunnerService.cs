namespace Percolator.Simulator.Features.Scenarios;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Simulator.Features.Scenarios.Model;

internal sealed class ScenarioRunnerService
{
    public Task ExecuteAsync(ScenarioDocument scenario, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }
}
