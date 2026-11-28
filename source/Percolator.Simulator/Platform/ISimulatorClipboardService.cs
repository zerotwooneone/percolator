namespace Percolator.Simulator.Platform;

using System.Threading.Tasks;

public interface ISimulatorClipboardService
{
    Task SetTextAsync(string text);
    Task<string?> GetTextAsync();
}
