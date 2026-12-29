// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// FluentAvalonia realization of <see cref="IDialogService"/>. Centralizes all
/// modal construction so dialogs are never built in code-behind ([CB-007]).
/// </summary>
public sealed class DialogService : IDialogService
{
    /// <inheritdoc />
    public async Task<DialogResult> ShowAsync(DialogRequest request, CancellationToken ct = default, Windowing.IWindowHandle? host = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var desktop = (Avalonia.Application.Current?.ApplicationLifetime
                as IClassicDesktopStyleApplicationLifetime)
                ?? throw new InvalidOperationException("Cannot display a modal dialog without an active main window.");

            // Explicit host wins: the summoner threads its own window via
            // IDialogContext.WindowHandle. Otherwise prefer the topmost active window —
            // prompts raised from modal dialogs (e.g. Add Connection's cross-relay
            // warning) must render in that dialog's overlay, not behind it on
            // MainWindow where they are unreachable.
            var hostWindow = host is Windowing.WindowHandle handle && handle.Window.IsVisible
                ? handle.Window
                : null;
            if (hostWindow is null)
            {
                var states = desktop.Windows.Select(w => (w.IsVisible, w.IsActive)).ToList();
                var hostIndex = SelectHostIndex(states);
                hostWindow = hostIndex >= 0 ? desktop.Windows[hostIndex] : desktop.MainWindow;
            }

            if (hostWindow is null)
            {
                throw new InvalidOperationException("Cannot display a modal dialog without an active main window.");
            }

            var dialog = new FAContentDialog
            {
                Title = request.Title,
                Content = request.Message,
                PrimaryButtonText = request.PrimaryButtonText,
                CloseButtonText = request.CloseButtonText,
                DefaultButton = FAContentDialogButton.Close
            };

            var result = await dialog.ShowAsync(hostWindow);
            return result == FAContentDialogResult.Primary ? DialogResult.Primary : DialogResult.None;
        });
    }

    /// <summary>
    /// Index of the last window that is both visible and active; when none is active,
    /// the last visible window; -1 when no window is visible (caller falls back to
    /// <c>MainWindow</c>). List order follows show order, so "last" is the topmost.
    /// </summary>
    internal static int SelectHostIndex(IReadOnlyList<(bool IsVisible, bool IsActive)> windows)
    {
        var lastActive = -1;
        var lastVisible = -1;
        for (var i = 0; i < windows.Count; i++)
        {
            if (!windows[i].IsVisible) continue;
            lastVisible = i;
            if (windows[i].IsActive) lastActive = i;
        }
        return lastActive >= 0 ? lastActive : lastVisible;
    }
}
