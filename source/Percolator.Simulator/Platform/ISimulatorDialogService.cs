namespace Percolator.Simulator.Platform;

using System.Threading.Tasks;

public interface ISimulatorDialogService
{
    Task<bool> ShowConfirmationAsync(string title, string message, string confirmText = "Confirm", string cancelText = "Cancel");
}
