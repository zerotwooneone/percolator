// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.TopBar;

using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Simulator.Features.Chaos;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.State.Models;
using R3;

public sealed partial class TopBarViewModel : ViewModelBase
{
    private readonly ISimulatorNetworkControlStateService _networkControl;
    private readonly ISimulatorTopologyStateService _topologyState;
    private readonly INotificationToastStateService _toastService;
    private readonly Percolator.Simulator.Features.Scenarios.Presets.ISimulatorPresetRunner? _presetRunner;

    [ObservableProperty]
    private string _statusText = "Running";

    [ObservableProperty]
    private string _statusDotColor = "#2EA043";

    [ObservableProperty]
    private string _virtualClockText = "UTC 00:00:00";

    [ObservableProperty]
    private bool _isTrafficPaused;

    [ObservableProperty]
    private int _latencyMs;

    [ObservableProperty]
    private int _packetDropPercent;

    [ObservableProperty]
    private int _jitterMs;

    [ObservableProperty]
    private bool _hasActiveChaos;

    [ObservableProperty]
    private string _chaosBadgeText = "None";

    [ObservableProperty]
    private bool _isTelemetryDockVisible = true;

    public TopBarViewModel(
        ISimulatorNetworkControlStateService networkControl,
        ISimulatorTopologyStateService topologyState,
        INotificationToastStateService toastService,
        Percolator.Simulator.Features.Scenarios.Presets.ISimulatorPresetRunner? presetRunner = null)
    {
        _networkControl = networkControl ?? throw new ArgumentNullException(nameof(networkControl));
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _presetRunner = presetRunner;

        // Subscribe to pause state
        _networkControl.IsTrafficPaused
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(paused =>
            {
                IsTrafficPaused = paused;
                UpdateStatus();
            })
            .AddTo(ref Bag);

        // Subscribe to chaos profile
        _networkControl.ChaosProfile
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(profile =>
            {
                LatencyMs = profile.LatencyMs;
                PacketDropPercent = profile.PacketDropPercent;
                JitterMs = profile.JitterMs;
                HasActiveChaos = profile.IsActive;
                ChaosBadgeText = profile.IsActive
                    ? $"{profile.LatencyMs}ms | {profile.PacketDropPercent}% | ±{profile.JitterMs}ms"
                    : "None";
                UpdateStatus();
            })
            .AddTo(ref Bag);

        // Subscribe to virtual clock
        _networkControl.VirtualUtcNow
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(utc =>
            {
                VirtualClockText = $"UTC {utc:HH:mm:ss}";
            })
            .AddTo(ref Bag);
    }

    private void UpdateStatus()
    {
        if (IsTrafficPaused)
        {
            StatusText = "Traffic Paused";
            StatusDotColor = "#F85149"; // StatusDanger
        }
        else if (HasActiveChaos)
        {
            StatusText = "Chaos Active";
            StatusDotColor = "#D29922"; // StatusPending
        }
        else
        {
            StatusText = "Running";
            StatusDotColor = "#2EA043"; // StatusActive
        }
    }

    [RelayCommand]
    public void ToggleTrafficPause()
    {
        _networkControl.ToggleTrafficPause();
        var state = _networkControl.IsTrafficPaused.CurrentValue ? "Paused" : "Resumed";
        _toastService.Show("Network Traffic", $"Network delivery {state}.", _networkControl.IsTrafficPaused.CurrentValue ? ToastSeverity.Warning : ToastSeverity.Information);
    }

    [RelayCommand]
    public void ApplyChaosProfile()
    {
        var profile = new NetworkChaosProfile(LatencyMs, PacketDropPercent, JitterMs);
        _networkControl.SetChaosProfile(profile);
        _toastService.Show("Chaos Configured", $"Chaos profile applied: {ChaosBadgeText}", ToastSeverity.Information);
    }

    [RelayCommand]
    public void ResetChaos()
    {
        LatencyMs = 0;
        PacketDropPercent = 0;
        JitterMs = 0;
        _networkControl.ResetFaults();
        _toastService.Show("Faults Cleared", "Network latency, drop rate, and jitter reset to zero.", ToastSeverity.Success);
    }

    [RelayCommand]
    public async Task AdvanceTimeAsync(string deltaSecondsStr, CancellationToken ct)
    {
        if (double.TryParse(deltaSecondsStr, out var seconds))
        {
            var delta = TimeSpan.FromSeconds(seconds);
            await _networkControl.AdvanceVirtualTimeAsync(delta, ct);
            _toastService.Show("Virtual Time Advanced", $"Clock advanced by {delta}.", ToastSeverity.Information);
        }
    }

    [RelayCommand]
    public async Task RunPreset1Async(CancellationToken ct)
    {
        if (_presetRunner != null)
        {
            await _presetRunner.RunSymmetric1To1Async(ct);
        }
    }

    [RelayCommand]
    public async Task RunPreset2Async(CancellationToken ct)
    {
        if (_presetRunner != null)
        {
            await _presetRunner.RunMultiExchangeOption3AAsync(ct);
        }
    }

    [RelayCommand]
    public async Task RunPreset3Async(CancellationToken ct)
    {
        if (_presetRunner != null)
        {
            await _presetRunner.RunOfflineBufferingAndRecoveryAsync(ct);
        }
    }

    [RelayCommand]
    public async Task RunPreset4Async(CancellationToken ct)
    {
        if (_presetRunner != null)
        {
            await _presetRunner.RunGroupV2EpochRotationAsync(ct);
        }
    }

    [RelayCommand]
    public void ToggleTelemetryDock()
    {
        IsTelemetryDockVisible = !IsTelemetryDockVisible;
    }

    [RelayCommand]
    public async Task ResetEnvironmentAsync(CancellationToken ct)
    {
        await _topologyState.ResetEnvironmentAsync(ct);
        _networkControl.ResetFaults();
        _toastService.Show("Environment Reset", "All nodes terminated, ports released, and topology reset.", ToastSeverity.Warning);
    }
}
