// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.ExchangeInspector;

using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using R3;

public sealed partial class ExchangeInspectorViewModel : ViewModelBase
{
    private readonly IExchangeNodeFacade _facade;
    private readonly ISimulatorTopologyStateService _topologyState;

    public IExchangeNodeFacade Facade => _facade;

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private int _boundPort;

    [ObservableProperty]
    private string _endpointText;

    [ObservableProperty]
    private bool _isOnline;

    [ObservableProperty]
    private string _onlineToggleText = "● ONLINE";

    [ObservableProperty]
    private string _onlineToggleColor = "#2EA043";

    [ObservableProperty]
    private int _totalQueuedEnvelopes;

    [ObservableProperty]
    private int _totalMailboxes;

    public ExchangePolicyTabViewModel PolicyTab { get; }
    public ExchangeModerationTabViewModel ModerationTab { get; }
    public ExchangeMailboxesTabViewModel MailboxesTab { get; }
    public ExchangePreKeysAndGroupsTabViewModel PreKeysAndGroupsTab { get; }

    public ExchangeInspectorViewModel(
        IExchangeNodeFacade facade,
        ISimulatorTopologyStateService topologyState)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));

        _displayName = _facade.DisplayName;
        _boundPort = _facade.BoundPort;
        _endpointText = $"percolator://{_facade.Endpoint.Host}:{_facade.Endpoint.Port}";

        // Initialize child tab ViewModels
        PolicyTab = new ExchangePolicyTabViewModel(_facade);
        ModerationTab = new ExchangeModerationTabViewModel(_facade);
        MailboxesTab = new ExchangeMailboxesTabViewModel(_facade);
        PreKeysAndGroupsTab = new ExchangePreKeysAndGroupsTabViewModel(_facade);

        // Bind online state
        _facade.IsOnline
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(online =>
            {
                IsOnline = online;
                OnlineToggleText = online ? "● ONLINE" : "○ OFFLINE";
                OnlineToggleColor = online ? "#2EA043" : "#F85149";
            })
            .AddTo(ref Bag);

        // Subscribe to events
        _facade.Events
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(async evt =>
            {
                await RefreshCountersAsync();
                await MailboxesTab.RefreshMailboxesAsync();
                if (evt is ExchangeRegistrationModerationChangedEvent)
                {
                    await ModerationTab.RefreshRegistrationsAsync();
                }
            })
            .AddTo(ref Bag);

        _ = RefreshCountersAsync();
    }

    public async Task RefreshCountersAsync()
    {
        try
        {
            var queues = await _facade.GetMailboxQueuesAsync();
            TotalMailboxes = queues.Count;
            TotalQueuedEnvelopes = queues.Sum(q => q.HeldEnvelopeCount);
        }
        catch
        {
            // Ignore failure on background counter refresh
        }
    }

    [RelayCommand]
    public async Task ToggleOnlineAsync()
    {
        await _facade.SetOnlineAsync(!IsOnline);
    }

    protected override void DisposeCore()
    {
        PolicyTab.Dispose();
        ModerationTab.Dispose();
        MailboxesTab.Dispose();
        PreKeysAndGroupsTab.Dispose();
    }
}
