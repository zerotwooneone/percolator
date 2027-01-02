// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.PersonaInspector;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Common.Windowing;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Simulator.Features.Dialogs;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Platform;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Topology;
using R3;

public sealed partial class PersonaInspectorViewModel : ViewModelBase
{
    private readonly IPersonaNodeFacade _facade;
    private readonly ISimulatorTopologyStateService _topologyState;
    private readonly IWindowManager _windowManager;
    private readonly ISimulatorClipboardService _clipboard;
    private readonly ISimulatorFilePickerService _filePicker;

    public IPersonaNodeFacade Facade => _facade;

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private string _publicIdentityKeyHex;

    [ObservableProperty]
    private Bitmap? _identiconBitmap;

    [ObservableProperty]
    private int _linkedExchangeCount;

    [ObservableProperty]
    private bool _hasNoLinkedExchanges;

    [ObservableProperty]
    private string _linkedExchangesSummary = string.Empty;

    public PersonaConversationsTabViewModel ConversationsTab { get; }
    public PersonaInboundRequestsTabViewModel InboundRequestsTab { get; }
    public PersonaTransfersTabViewModel TransfersTab { get; }
    public PersonaCryptoTabViewModel CryptoTab { get; }
    public PersonaExchangesTabViewModel ExchangesTab { get; }

    public PersonaInspectorViewModel(
        IPersonaNodeFacade facade,
        ISimulatorTopologyStateService topologyState,
        IWindowManager windowManager,
        ISimulatorClipboardService clipboard,
        ISimulatorFilePickerService filePicker)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _filePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));

        _displayName = _facade.DisplayName;
        _publicIdentityKeyHex = _facade.PublicIdentityId.ToString();

        UpdateIdenticonBitmap(_facade.IdenticonPng);

        // Initialize child tab ViewModels
        ConversationsTab = new PersonaConversationsTabViewModel(_facade, _filePicker);
        InboundRequestsTab = new PersonaInboundRequestsTabViewModel(_facade);
        TransfersTab = new PersonaTransfersTabViewModel(_facade, _filePicker);
        CryptoTab = new PersonaCryptoTabViewModel(_facade);
        ExchangesTab = new PersonaExchangesTabViewModel(_facade, _windowManager);

        // Subscribe to persona facade events
        _facade.Events
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(async evt =>
            {
                if (evt is PersonaMessageReceivedEvent)
                {
                    await ConversationsTab.RefreshConversationsAsync();
                    await ConversationsTab.LoadTranscriptAsync();
                }
                else if (evt is PersonaDrainStateChangedEvent)
                {
                    await ExchangesTab.RefreshExchangesAsync();
                    await RefreshHeaderStateAsync();
                }
                else if (evt is PersonaInboundRequestReceivedEvent or PersonaInboundRequestResolvedEvent)
                {
                    await InboundRequestsTab.RefreshRequestsAsync();
                    await ConversationsTab.RefreshConversationsAsync();
                }
                else if (evt is PersonaExchangeBindingChangedEvent)
                {
                    await ExchangesTab.RefreshExchangesAsync();
                    await RefreshHeaderStateAsync();
                }
                else if (evt is PersonaCryptoStateChangedEvent)
                {
                    await CryptoTab.RefreshCryptoStateAsync();
                }
                else if (evt is PersonaChannelUpdatedEvent)
                {
                    await ConversationsTab.RefreshConversationsAsync();
                }
                else if (evt is PersonaProfileUpdatedEvent prof)
                {
                    DisplayName = prof.DisplayName;
                    UpdateIdenticonBitmap(prof.IdenticonPng);
                }
            })
            .AddTo(ref Bag);

        _ = RefreshHeaderStateAsync();
    }

    private void UpdateIdenticonBitmap(byte[] pngBytes)
    {
        if (pngBytes != null && pngBytes.Length > 0)
        {
            try
            {
                using var ms = new MemoryStream(pngBytes);
                IdenticonBitmap = new Bitmap(ms);
            }
            catch
            {
                IdenticonBitmap = null;
            }
        }
    }

    public async Task RefreshHeaderStateAsync()
    {
        try
        {
            var exchanges = await _facade.GetLinkedExchangesAsync();
            LinkedExchangeCount = exchanges.Count;
            HasNoLinkedExchanges = exchanges.Count == 0;
            LinkedExchangesSummary = exchanges.Count > 0
                ? string.Join(", ", System.Linq.Enumerable.Select(exchanges, e => $"{e.Endpoint.Host}:{e.Endpoint.Port}"))
                : "None";
        }
        catch
        {
            // Ignore failure on background header refresh
        }
    }

    [RelayCommand]
    public async Task CopyIdentityKeyAsync()
    {
        if (!string.IsNullOrWhiteSpace(PublicIdentityKeyHex))
        {
            await _clipboard.SetTextAsync(PublicIdentityKeyHex);
        }
    }

    [RelayCommand]
    public async Task OpenConnectToPeerDialogAsync()
    {
        var result = await _windowManager.ShowDialogAsync<ConnectToPeerDialogViewModel, SimulatedNodeId, bool>(_facade.NodeId);
        if (result == true)
        {
            await ConversationsTab.RefreshConversationsAsync();
            await InboundRequestsTab.RefreshRequestsAsync();
        }
    }

    [RelayCommand]
    public async Task OpenShareInvitationDialogAsync()
    {
        await _windowManager.ShowDialogAsync<ShareInvitationDialogViewModel, SimulatedNodeId, string>(_facade.NodeId);
    }

    [RelayCommand]
    public async Task OpenNewGroupDialogAsync()
    {
        var result = await _windowManager.ShowDialogAsync<NewGroupDialogViewModel, SimulatedNodeId, ChannelId>(_facade.NodeId);
        if (result != default)
        {
            await ConversationsTab.RefreshConversationsAsync();
        }
    }

    [RelayCommand]
    public async Task RerollProfileAsync(CancellationToken ct)
    {
        var newName = WordPairNameGenerator.Generate();
        var seed = (uint)newName.GetHashCode();
        var png = IdenticonGenerator.CreatePng(seed);
        _topologyState.UpdatePersonaProfile(_facade.NodeId, newName, png);
        await _facade.RerollProfileAsync(newName, ct);
    }

    protected override void DisposeCore()
    {
        ConversationsTab.Dispose();
        InboundRequestsTab.Dispose();
        TransfersTab.Dispose();
        CryptoTab.Dispose();
        ExchangesTab.Dispose();
    }
}
