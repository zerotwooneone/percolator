namespace Percolator.Simulator.Features.Shell;

using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    [ObservableProperty]
    private bool _isPlatformMismatchWarningVisible;

    [ObservableProperty]
    private string _platformMismatchWarningMessage = string.Empty;

    public MainWindowViewModel()
    {
#if !WINDOWS
        if (OperatingSystem.IsWindows())
        {
            IsPlatformMismatchWarningVisible = true;
            PlatformMismatchWarningMessage =
                "PLATFORM TARGET MISMATCH: Running on Windows with the generic 'net10.0' build target. " +
                "SChannel TLS 1.3 and NTFS sparse files require 'net10.0-windows10.0.19041.0'. " +
                "In Rider, switch the Run Configuration Target Framework to 'net10.0-windows10.0.19041.0'.";
        }
#endif
    }

    [RelayCommand]
    private void DismissPlatformWarning()
    {
        IsPlatformMismatchWarningVisible = false;
    }
}
