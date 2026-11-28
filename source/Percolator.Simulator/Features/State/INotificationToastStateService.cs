// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.
namespace Percolator.Simulator.Features.State;

using System;
using R3;

public enum ToastSeverity
{
    Information,
    Success,
    Warning,
    Error
}

public sealed record ToastNotification(string Title, string Message, ToastSeverity Severity);

public interface INotificationToastStateService : IDisposable
{
    ReadOnlyReactiveProperty<ToastNotification?> ActiveToast { get; }
    void Show(string title, string message, ToastSeverity severity = ToastSeverity.Information);
    void Dismiss();
}
