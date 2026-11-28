// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.TopologyRail;

using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.State.Models;
using Percolator.Simulator.Features.Topology;

public sealed partial class PersonaRailItemViewModel : ViewModelBase
{
    private readonly ISimulatorTopologyStateService _topologyState;

    public SimulatedNodeId NodeId { get; }

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private byte[] _identiconPng;

    [ObservableProperty]
    private string _shortIdentityHex;

    [ObservableProperty]
    private bool _isDrainActive;

    [ObservableProperty]
    private string _drainButtonText = "DRAIN";

    [ObservableProperty]
    private string _drainButtonColor = "#2EA043";

    [ObservableProperty]
    private int _linkedExchangeCount;

    [ObservableProperty]
    private int _pendingRequestCount;

    [ObservableProperty]
    private int _unreadMessageCount;

    [ObservableProperty]
    private bool _hasUnread;

    [ObservableProperty]
    private bool _isSelected;

    public PersonaRailItemViewModel(
        PersonaSummary summary,
        ISimulatorTopologyStateService topologyState)
    {
        ArgumentNullException.ThrowIfNull(summary);
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));

        NodeId = summary.NodeId;
        _displayName = summary.DisplayName;
        _identiconPng = summary.IdenticonPng;
        _shortIdentityHex = summary.ShortIdentityHex;
        _isDrainActive = summary.IsDrainActive;
        _drainButtonText = summary.IsDrainActive ? "DRAIN" : "OFF";
        _drainButtonColor = summary.IsDrainActive ? "#2EA043" : "#F85149";
        _linkedExchangeCount = summary.LinkedExchangeCount;
        _pendingRequestCount = summary.PendingRequestCount;
        _unreadMessageCount = summary.UnreadMessageCount;
        _hasUnread = summary.UnreadMessageCount > 0;
    }

    public void Update(PersonaSummary summary)
    {
        DisplayName = summary.DisplayName;
        IdenticonPng = summary.IdenticonPng;
        ShortIdentityHex = summary.ShortIdentityHex;
        IsDrainActive = summary.IsDrainActive;
        DrainButtonText = summary.IsDrainActive ? "DRAIN" : "OFF";
        DrainButtonColor = summary.IsDrainActive ? "#2EA043" : "#F85149";
        LinkedExchangeCount = summary.LinkedExchangeCount;
        PendingRequestCount = summary.PendingRequestCount;
        UnreadMessageCount = summary.UnreadMessageCount;
        HasUnread = summary.UnreadMessageCount > 0;
    }

    [RelayCommand]
    public async Task ToggleDrainAsync()
    {
        if (_topologyState.TryGetPersonaFacade(NodeId, out var facade))
        {
            await facade.SetDrainActiveAsync(!IsDrainActive);
        }
    }
}
