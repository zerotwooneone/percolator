// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.TelemetryDock;

using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using R3;

public sealed partial class TelemetryDockViewModel : ViewModelBase
{
    private readonly IProtocolTelemetryStateService _telemetryState;

    [ObservableProperty]
    private string _headerText = "PROTOCOL TELEMETRY & WIRE INSPECTOR (0 events)";

    [ObservableProperty]
    private int _eventCount;

    public TelemetryDockViewModel(IProtocolTelemetryStateService telemetryState)
    {
        _telemetryState = telemetryState ?? throw new ArgumentNullException(nameof(telemetryState));

        _telemetryState.EventRecorded
            .Subscribe(_ =>
            {
                EventCount = _telemetryState.Events.Count;
                HeaderText = $"PROTOCOL TELEMETRY & WIRE INSPECTOR ({EventCount} events)";
            })
            .AddTo(ref Bag);
    }

    [RelayCommand]
    public void Clear()
    {
        _telemetryState.Clear();
        EventCount = 0;
        HeaderText = "PROTOCOL TELEMETRY & WIRE INSPECTOR (0 events)";
    }
}
