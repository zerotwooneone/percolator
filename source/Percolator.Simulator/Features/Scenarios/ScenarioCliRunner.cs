namespace Percolator.Simulator.Features.Scenarios;

using System;
using System.Threading.Tasks;

internal static class ScenarioCliRunner
{
    public static Task<int> RunAsync(string[] args)
    {
        Console.WriteLine("[ScenarioCliRunner] Headless scenario runner will be re-enabled in SIM-006.");
        return Task.FromResult(0);
    }
}
