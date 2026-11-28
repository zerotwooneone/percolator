// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.Shell;

using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Common.Windowing;
using Percolator.Simulator.Features.ExchangeInspector;
using Percolator.Simulator.Features.PersonaInspector;
using Percolator.Simulator.Platform;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.State.Models;
using Percolator.Simulator.Features.TelemetryDock;
using Percolator.Simulator.Features.TopBar;
using Percolator.Simulator.Features.TopologyRail;
using R3;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly ISimulatorTopologyStateService _topologyState;
    private readonly ISimulatorNetworkControlStateService _networkControl;
    private readonly INotificationToastStateService _toastService;
    private readonly IWindowManager _windowManager;
    private readonly ISimulatorClipboardService _clipboard;
    private readonly ISimulatorFilePickerService _filePicker;

    public TopBarViewModel TopBar { get; }
    public TopologyRailViewModel TopologyRail { get; }
    public TelemetryDockViewModel TelemetryDock { get; }

    [ObservableProperty]
    private ViewModelBase? _activeInspector;

    [ObservableProperty]
    private bool _isPlatformMismatchWarningVisible;

    [ObservableProperty]
    private string _platformMismatchWarningMessage = string.Empty;

    [ObservableProperty]
    private ToastNotification? _activeToast;

    [ObservableProperty]
    private bool _hasActiveToast;

    [ObservableProperty]
    private string _toastSeverityColor = "#2F81F7";

    [ObservableProperty]
    private string _toastIcon = "ℹ️";

    [ObservableProperty]
    private bool _hasSelectedNode;

    [ObservableProperty]
    private string _selectedNodeTitle = string.Empty;

    [ObservableProperty]
    private string _selectedNodeKindText = string.Empty;

    public MainWindowViewModel(
        TopBarViewModel topBar,
        TopologyRailViewModel topologyRail,
        TelemetryDockViewModel telemetryDock,
        ISimulatorTopologyStateService topologyState,
        ISimulatorNetworkControlStateService networkControl,
        INotificationToastStateService toastService,
        IWindowManager windowManager,
        ISimulatorClipboardService clipboard,
        ISimulatorFilePickerService filePicker)
    {
        TopBar = topBar ?? throw new ArgumentNullException(nameof(topBar));
        TopologyRail = topologyRail ?? throw new ArgumentNullException(nameof(topologyRail));
        TelemetryDock = telemetryDock ?? throw new ArgumentNullException(nameof(telemetryDock));
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));
        _networkControl = networkControl ?? throw new ArgumentNullException(nameof(networkControl));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _filePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));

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

        // Subscribe to ActiveToast
        _toastService.ActiveToast
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(toast =>
            {
                ActiveToast = toast;
                HasActiveToast = toast != null;
                if (toast != null)
                {
                    (ToastSeverityColor, ToastIcon) = toast.Severity switch
                    {
                        ToastSeverity.Success => ("#2EA043", "✅"),
                        ToastSeverity.Warning => ("#D29922", "⚠️"),
                        ToastSeverity.Error => ("#F85149", "❌"),
                        _ => ("#2F81F7", "ℹ️")
                    };
                }
            })
            .AddTo(ref Bag);

        // Subscribe to SelectedNode to update workspace inspector
        _topologyState.SelectedNode
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(selected =>
            {
                _activeInspector?.Dispose();
                _activeInspector = null;

                HasSelectedNode = selected != null;
                if (selected == null)
                {
                    SelectedNodeTitle = string.Empty;
                    SelectedNodeKindText = string.Empty;
                    ActiveInspector = null;
                }
                else if (selected.Value.Kind == SimulatedNodeKind.Exchange)
                {
                    SelectedNodeKindText = "SOVEREIGN EXCHANGE (RELAY)";
                    if (_topologyState.TryGetExchangeFacade(selected.Value.NodeId, out var facade))
                    {
                        SelectedNodeTitle = $"{facade.DisplayName} ({facade.Endpoint})";
                        ActiveInspector = new ExchangeInspectorViewModel(facade, _topologyState);
                    }
                    else
                    {
                        ActiveInspector = null;
                    }
                }
                else
                {
                    SelectedNodeKindText = "CLIENT PERSONA";
                    if (_topologyState.TryGetPersonaFacade(selected.Value.NodeId, out var facade))
                    {
                        SelectedNodeTitle = facade.DisplayName;
                        ActiveInspector = new PersonaInspectorViewModel(facade, _topologyState, _windowManager, _clipboard, _filePicker);
                    }
                    else
                    {
                        ActiveInspector = null;
                    }
                }
            })
            .AddTo(ref Bag);
    }

    [RelayCommand]
    private void DismissPlatformWarning()
    {
        IsPlatformMismatchWarningVisible = false;
    }

    [RelayCommand]
    public async Task OpenAddExchangeAsync()
    {
        await TopologyRail.OpenAddExchangeCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    public async Task OpenAddPersonaAsync()
    {
        await TopologyRail.OpenAddPersonaCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    public void ToggleTelemetryDock()
    {
        TopBar.ToggleTelemetryDockCommand.Execute(null);
    }

    [RelayCommand]
    public void ToggleTrafficPause()
    {
        TopBar.ToggleTrafficPauseCommand.Execute(null);
    }

    [RelayCommand]
    public void DismissToast()
    {
        _toastService.Dismiss();
    }

    [RelayCommand]
    public void Escape()
    {
        if (HasActiveToast)
        {
            _toastService.Dismiss();
        }
    }

    protected override void DisposeCore()
    {
        ActiveInspector?.Dispose();
        TopBar.Dispose();
        TopologyRail.Dispose();
        TelemetryDock.Dispose();
    }
}
