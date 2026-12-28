// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;

/// <summary>
/// <see cref="IToastService"/> backed by a lazy <see cref="WindowNotificationManager"/>
/// installed on the shell window's adorner layer (mirrors <see cref="PlatformNotificationBridge"/>).
/// The manager's built-in expiration dismisses toasts — no timer code (VM-010).
/// </summary>
public class AvaloniaToastService : IToastService
{
    private static readonly TimeSpan ToastLifetime = TimeSpan.FromSeconds(4);

    private readonly ILogger<AvaloniaToastService> _logger;
    private readonly Func<Window?> _mainWindowAccessor;

    private Window? _notificationWindow;
    private WindowNotificationManager? _notificationManager;

    public AvaloniaToastService(ILogger<AvaloniaToastService> logger)
        : this(logger, ResolveMainWindow)
    {
    }

    internal AvaloniaToastService(ILogger<AvaloniaToastService> logger, Func<Window?> mainWindowAccessor)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _mainWindowAccessor = mainWindowAccessor ?? throw new ArgumentNullException(nameof(mainWindowAccessor));
    }

    public void Show(string message, ToastKind kind = ToastKind.Info)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        if (Dispatcher.UIThread.CheckAccess())
        {
            ShowCore(message, kind);
        }
        else
        {
            Dispatcher.UIThread.Post(() => ShowCore(message, kind));
        }
    }

    private void ShowCore(string message, ToastKind kind)
    {
        try
        {
            var window = _mainWindowAccessor();
            if (window is null)
            {
                _logger.LogDebug("Toast dropped — no main window yet: [{Kind}] {Message}", kind, message);
                return;
            }

            if (!ReferenceEquals(_notificationWindow, window))
            {
                _notificationWindow = window;
                _notificationManager = CreateManager(window);
            }

            if (_notificationManager is null)
            {
                _logger.LogDebug("Toast dropped — notification manager unavailable: [{Kind}] {Message}", kind, message);
                return;
            }

            ShowNotification(
                _notificationManager,
                new Notification(TitleFor(kind), message, MapKind(kind), ToastLifetime));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Toast notification suppressed");
        }
    }

    /// <summary>Creates the adorner manager for a new host window (one per window instance).</summary>
    protected virtual WindowNotificationManager CreateManager(Window host) =>
        new(host)
        {
            Position = NotificationPosition.BottomRight,
            MaxItems = 3
        };

    /// <summary>Delivery seam — forwards the composed notification to the manager.</summary>
    protected virtual void ShowNotification(WindowNotificationManager manager, Notification notification) =>
        manager.Show(notification);

    private static Window? ResolveMainWindow() =>
        Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;

    private static string TitleFor(ToastKind kind) => kind switch
    {
        ToastKind.Success => "Done",
        ToastKind.Warning => "Heads up",
        ToastKind.Error => "Error",
        _ => "Percolator",
    };

    private static NotificationType MapKind(ToastKind kind) => kind switch
    {
        ToastKind.Success => NotificationType.Success,
        ToastKind.Warning => NotificationType.Warning,
        ToastKind.Error => NotificationType.Error,
        _ => NotificationType.Information,
    };
}
