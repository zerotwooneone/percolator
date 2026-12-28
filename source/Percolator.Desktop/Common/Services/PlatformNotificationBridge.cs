// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>
/// Default <see cref="IPlatformNotificationBridge"/>: a <see cref="WindowNotificationManager"/>
/// in-app toast when the shell window is visible, plus a non-throwing OS dispatch —
/// <c>notify-send</c> on Linux when present; on platforms without a managed-safe dispatch
/// path the in-app banner is the fallback (zero unmanaged COM dependencies).
/// </summary>
public sealed class PlatformNotificationBridge : IPlatformNotificationBridge
{
    // Probed on a background task at construction — a static field initializer would
    // stall the first type access (possibly on the UI thread) up to the 2s process timeout.
    private readonly Task<bool> _notifySendAvailable = Task.Run(ProbeNotifySend);

    private readonly ILogger<PlatformNotificationBridge> _logger;

    // The manager installs into the window's adorner layer — one per window, swapped
    // when the shell window instance changes on lock/unlock.
    private Avalonia.Controls.Window? _notificationWindow;
    private WindowNotificationManager? _notificationManager;

    public PlatformNotificationBridge(ILogger<PlatformNotificationBridge> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task ShowMessageNotificationAsync(
        string title,
        string body,
        PublicIdentityId personaId,
        PublicIdentityId? relayId,
        ChannelId channelId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(body);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Avalonia.Application.Current?.ApplicationLifetime
                    is IClassicDesktopStyleApplicationLifetime desktop
                && desktop.MainWindow is { IsVisible: true } window)
            {
                if (!ReferenceEquals(_notificationWindow, window))
                {
                    _notificationWindow = window;
                    _notificationManager = new WindowNotificationManager(window)
                    {
                        Position = NotificationPosition.TopRight,
                        MaxItems = 3
                    };
                }

                _notificationManager?.Show(new Notification(title, body, NotificationType.Information));
            }
        });

        if (OperatingSystem.IsLinux() && await _notifySendAvailable.ConfigureAwait(false))
        {
            TryNotifySend(title, body);
        }
    }

    private static bool ProbeNotifySend()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "notify-send",
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            process?.WaitForExit(2000);
            return process?.ExitCode == 0;
        }
        catch
        {
            // notify-send absent or probe timed out — in-app banner remains the fallback.
            return false;
        }
    }

    private void TryNotifySend(string title, string body)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "notify-send",
                ArgumentList = { "--app-name=Percolator", title, body },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "OS notification dispatch via notify-send failed");
        }
    }
}
