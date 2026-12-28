// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

/// <summary>Severity for an in-app toast notification.</summary>
public enum ToastKind
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>
/// In-app toast feedback (BottomRight banner). Distinct from
/// <see cref="IPlatformNotificationBridge"/>, which owns *message* notifications and OS
/// dispatch — this is transient UI feedback for user-initiated actions (copy, save,
/// queued send). Implementations must self-expire the toast (no caller timer) — VM-010.
/// </summary>
public interface IToastService
{
    /// <summary>Shows a transient in-app toast. Safe to call from any thread.</summary>
    void Show(string message, ToastKind kind = ToastKind.Info);
}
