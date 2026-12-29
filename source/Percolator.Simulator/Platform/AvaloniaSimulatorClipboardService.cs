namespace Percolator.Simulator.Platform;

using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;

public sealed class AvaloniaSimulatorClipboardService : ISimulatorClipboardService
{
    private static Avalonia.Input.Platform.IClipboard? GetClipboard()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            return desktop.MainWindow?.Clipboard;
        }

        return null;
    }

    public Task SetTextAsync(string text)
    {
        var clipboard = GetClipboard();
        return clipboard != null ? clipboard.SetTextAsync(text) : Task.CompletedTask;
    }

    public Task<string?> GetTextAsync()
    {
        var clipboard = GetClipboard();
        return clipboard != null ? clipboard.TryGetTextAsync() : Task.FromResult<string?>(null);
    }
}
