namespace Percolator.Simulator.Platform;

using System.Threading.Tasks;

public interface ISimulatorFilePickerService
{
    Task<string?> PickOpenFileAsync(string title, string[]? filters = null);
    Task<string?> PickFolderAsync(string title);
}
