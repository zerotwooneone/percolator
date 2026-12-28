namespace Percolator.Simulator.Platform;

using System.Threading.Tasks;
using FluentAvalonia.UI.Controls;

public sealed class AvaloniaSimulatorDialogService : ISimulatorDialogService
{
    public async Task<bool> ShowConfirmationAsync(string title, string message, string confirmText = "Confirm", string cancelText = "Cancel")
    {
        var dialog = new FAContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = confirmText,
            CloseButtonText = cancelText,
            DefaultButton = FAContentDialogButton.Primary
        };

        var result = await dialog.ShowAsync();
        return result == FAContentDialogResult.Primary;
    }
}
