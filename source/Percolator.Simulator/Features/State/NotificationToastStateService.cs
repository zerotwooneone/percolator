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
    private long _toastSeq;
    private bool _disposed;

    public ReadOnlyReactiveProperty<ToastNotification?> ActiveToast => _activeToast;

    public NotificationToastStateService(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public void Show(string title, string message, ToastSeverity severity = ToastSeverity.Information)
    {
        var toast = new ToastNotification(title, message, severity);
        long currentSeq;

        lock (_lock)
        {
            if (_disposed) return;

            currentSeq = ++_toastSeq;
            _dismissTimer?.Dispose();
            _dismissTimer = _timeProvider.CreateTimer(
                s => DismissIfSequenceMatch((long)s!),
                currentSeq,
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

            _toastSeq++;
            _dismissTimer?.Dispose();
            _dismissTimer = null;
        }

        _activeToast.Value = null;
    }

    private void DismissIfSequenceMatch(long expectedSeq)
    {
        var shouldClear = false;
        lock (_lock)
        {
            if (_disposed || _toastSeq != expectedSeq) return;

            _dismissTimer?.Dispose();
            _dismissTimer = null;
            shouldClear = true;
        }

        if (shouldClear)
        {
            _activeToast.Value = null;
        }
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
