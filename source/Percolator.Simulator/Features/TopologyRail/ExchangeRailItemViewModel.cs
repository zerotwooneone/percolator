// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.TopologyRail;

using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.State.Models;
using Percolator.Simulator.Features.Topology;

public sealed partial class ExchangeRailItemViewModel : ViewModelBase
{
    private readonly ISimulatorTopologyStateService _topologyState;

    public SimulatedNodeId NodeId { get; }

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private int _port;

    [ObservableProperty]
    private string _endpointText;

    [ObservableProperty]
    private bool _isOnline;

    [ObservableProperty]
    private string _statusColor = "#2EA043";

    [ObservableProperty]
    private string _onlineButtonText = "ON";

    [ObservableProperty]
    private string _onlineButtonColor = "#2EA043";

    [ObservableProperty]
    private RelayRegistrationStrategy _strategy;

    [ObservableProperty]
    private string _strategyText = "Open";

    [ObservableProperty]
    private string _strategyBadgeColor = "#2EA043";

    [ObservableProperty]
    private int _heldEnvelopeCount;

    [ObservableProperty]
    private int _mailboxCount;

    [ObservableProperty]
    private bool _isSelected;

    public ExchangeRailItemViewModel(
        ExchangeSummary summary,
        ISimulatorTopologyStateService topologyState)
    {
        ArgumentNullException.ThrowIfNull(summary);
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));

        NodeId = summary.NodeId;
        _displayName = summary.DisplayName;
        _port = summary.Port;
        _endpointText = summary.EndpointText;
        _isOnline = summary.IsOnline;
        _strategy = summary.Strategy;
        _heldEnvelopeCount = summary.HeldEnvelopeCount;
        _mailboxCount = summary.MailboxCount;

        UpdateVisuals();
    }

    public void Update(ExchangeSummary summary)
    {
        DisplayName = summary.DisplayName;
        Port = summary.Port;
        EndpointText = summary.EndpointText;
        IsOnline = summary.IsOnline;
        Strategy = summary.Strategy;
        HeldEnvelopeCount = summary.HeldEnvelopeCount;
        MailboxCount = summary.MailboxCount;

        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        StatusColor = IsOnline ? "#2EA043" : "#F85149";
        OnlineButtonText = IsOnline ? "ON" : "OFF";
        OnlineButtonColor = IsOnline ? "#2EA043" : "#F85149";

        (StrategyText, StrategyBadgeColor) = Strategy switch
        {
            RelayRegistrationStrategy.Open => ("Open", "#2EA043"),
            RelayRegistrationStrategy.ApprovalRequired => ("Approval", "#D29922"),
            RelayRegistrationStrategy.Closed => ("Closed", "#F85149"),
            _ => ("Unknown", "#8B949E")
        };
    }

    [RelayCommand]
    public async Task ToggleOnlineAsync()
    {
        if (_topologyState.TryGetExchangeFacade(NodeId, out var facade))
        {
            await facade.SetOnlineAsync(!IsOnline);
        }
    }
}
