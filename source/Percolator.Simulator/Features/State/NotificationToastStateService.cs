// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.
namespace Percolator.Simulator.Features.State;

using System;
using System.Threading;
using R3;

public sealed class NotificationToastStateService : INotificationToastStateService
{
    private readonly ReactiveProperty<ToastNotification?> _activeToast = new(null);
    private readonly TimeProvider _timeProvider;
    private readonly object _lock = new();
    private ITimer? _dismissTimer;
    private bool _disposed;

    public ReadOnlyReactiveProperty<ToastNotification?> ActiveToast => _activeToast;

    public NotificationToastStateService(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public void Show(string title, string message, ToastSeverity severity = ToastSeverity.Information)
    {
        var toast = new ToastNotification(title, message, severity);

        lock (_lock)
        {
            if (_disposed) return;

            _dismissTimer?.Dispose();
            _dismissTimer = _timeProvider.CreateTimer(
                _ => Dismiss(),
                null,
                TimeSpan.FromSeconds(4),
                Timeout.InfiniteTimeSpan);
        }

        // Out-of-lock property publication per [UISS-004]
        _activeToast.Value = toast;
    }

    public void Dismiss()
    {
        lock (_lock)
        {
            if (_disposed) return;

            _dismissTimer?.Dispose();
            _dismissTimer = null;
        }

        _activeToast.Value = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;

            _dismissTimer?.Dispose();
            _dismissTimer = null;
        }

        _activeToast.Dispose();
    }
}
