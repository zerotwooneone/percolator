namespace Percolator.Desktop.Common.Windowing;

/// <summary>
/// Opaque reference to the window hosting a dialog ViewModel. ViewModels pass it
/// back to services that need a visual host (e.g. <c>IDialogService</c>) without
/// ever touching <see cref="Avalonia.Controls.Window"/> themselves.
/// </summary>
public interface IWindowHandle
{
}

/// <summary>
/// Realization wrapping the Avalonia window that hosts a dialog ViewModel.
/// Constructed by <see cref="WindowManager"/> once the window exists.
/// </summary>
internal sealed record WindowHandle(Avalonia.Controls.Window Window) : IWindowHandle;
