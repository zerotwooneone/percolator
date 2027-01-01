// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Application.Connections;
using Percolator.Desktop.Common.Collections;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Inspector.Services;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

/// <summary>
/// ViewModel governing the 240px contextual Chats sidebar (Right Sidebar pane in MainWindow).
/// Renders one unified conversation list (direct + group) scoped to the relay selected on the
/// Left Rail, with All/Direct/Groups icon filters and pin-first canonical ordering,
/// plus zero-relay onboarding state ([DESK-08], [VIEW-001]).
/// </summary>
public sealed partial class ChatsSidebarViewModel : ViewModelBase
{
    private readonly IShellNavigationStateService _navigationService;
    private readonly IConversationStateService _conversationStateService;
    private readonly IRelayStateService _relayStateService;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IWindowManager _windowManager;
    private readonly IDialogService _dialogService;
    private readonly IPeerDeletionWorkflow _peerDeletionWorkflow;
    private readonly IInspectorActionService _inspectorActions;
    private readonly IConversationMuteStateService _muteState;
    private readonly IConversationPinStateService _pinState;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ChatsSidebarViewModel> _logger;

    private readonly ObservableList<ConversationSummaryModel> _conversationList = new();
    private readonly object _lock = new();

    [ObservableProperty]
    private string _headerTitle = "Percolator";

    [ObservableProperty]
    private ConversationSummaryModel? _selectedConversation;

    /// <summary>Active list filter; <see cref="ConversationListFilter.All"/> is the default.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterDirect))]
    [NotifyPropertyChangedFor(nameof(IsFilterGroups))]
    [NotifyPropertyChangedFor(nameof(EmptyStateText))]
    private ConversationListFilter _selectedFilter = ConversationListFilter.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyConversations))]
    private int _visibleCount;

    /// <summary>True when a relay is selected on the Left Rail — the list only renders then.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoRelaySelected))]
    private bool _hasSelectedRelay;

    /// <summary>Selected relay id backing the list filter (null when Left Rail is None).</summary>
    [ObservableProperty]
    private PublicIdentityId? _selectedRelayId;

    /// <summary>Endpoint of the selected relay, used to pre-seed group creation.</summary>
    public Percolator.Domain.Delivery.ValueObjects.RelayEndpoint? SelectedRelayEndpoint { get; private set; }

    /// <summary>True when the relay has an alias distinct from its endpoint — hides the
    /// redundant subtitle when <see cref="HeaderTitle"/> already renders the raw endpoint.</summary>
    [ObservableProperty]
    private bool _showRelayEndpoint;

    public ChatsSidebarViewModel(
        IShellNavigationStateService navigationService,
        IConversationStateService conversationStateService,
        IRelayStateService relayStateService,
        ICurrentPersonaService currentPersonaService,
        IWindowManager windowManager,
        IDialogService dialogService,
        IPeerDeletionWorkflow peerDeletionWorkflow,
        IInspectorActionService inspectorActions,
        IConversationMuteStateService muteState,
        IConversationPinStateService pinState,
        TimeProvider timeProvider,
        ILogger<ChatsSidebarViewModel> logger)
    {
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _conversationStateService = conversationStateService ?? throw new ArgumentNullException(nameof(conversationStateService));
        _relayStateService = relayStateService ?? throw new ArgumentNullException(nameof(relayStateService));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _peerDeletionWorkflow = peerDeletionWorkflow ?? throw new ArgumentNullException(nameof(peerDeletionWorkflow));
        _inspectorActions = inspectorActions ?? throw new ArgumentNullException(nameof(inspectorActions));
        _muteState = muteState ?? throw new ArgumentNullException(nameof(muteState));
        _pinState = pinState ?? throw new ArgumentNullException(nameof(pinState));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var conversationView = _conversationList.CreateView(x => x);
        FilteredConversations = SynchronizationContext.Current != null
            ? conversationView.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : conversationView.ToNotifyCollectionChanged();
        FilteredConversations.AddTo(ref Bag);
        conversationView.AddTo(ref Bag);

        _navigationService.ActiveLeftRailTarget
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(target =>
            {
                UpdateHeaderTitle(target);
                RefreshFilteredConversations(target);
            })
            .AddTo(ref Bag);

        _conversationStateService.Conversations.ObserveChanged()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => RefreshFilteredConversations(_navigationService.ActiveLeftRailTarget.CurrentValue))
            .AddTo(ref Bag);

        _navigationService.SelectedConversationId
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(channelId =>
            {
                if (channelId == null)
                {
                    if (_selectedConversation != null)
                    {
                        _selectedConversation = null;
                        OnPropertyChanged(nameof(SelectedConversation));
                    }
                }
                else
                {
                    var match = _conversationList.FirstOrDefault(c => c.ConversationId == channelId);
                    if (!ReferenceEquals(_selectedConversation, match))
                    {
                        _selectedConversation = match;
                        OnPropertyChanged(nameof(SelectedConversation));
                    }
                }

                ApplySelectionFlags();
            })
            .AddTo(ref Bag);
    }

    /// <summary>
    /// Synchronized collection of direct + group conversations on the selected relay,
    /// filtered by <see cref="SelectedFilter"/> and canonically ordered by
    /// <c>ConversationStateService</c> (pinned first, then recency) ([VM-019]).
    /// </summary>
    public INotifyCollectionChangedSynchronizedViewList<ConversationSummaryModel> FilteredConversations { get; }

    public bool IsFilterAll => SelectedFilter == ConversationListFilter.All;
    public bool IsFilterDirect => SelectedFilter == ConversationListFilter.Direct;
    public bool IsFilterGroups => SelectedFilter == ConversationListFilter.Groups;

    public bool HasAnyConversations => VisibleCount > 0;
    public bool HasNoRelaySelected => !HasSelectedRelay;

    /// <summary>Per-filter empty-state copy shown when the filtered list is empty.</summary>
    public string EmptyStateText => SelectedFilter switch
    {
        ConversationListFilter.Direct => "No direct messages on this relay.",
        ConversationListFilter.Groups => "No groups on this relay.",
        _ => "No conversations on this relay.",
    };

    partial void OnSelectedConversationChanged(ConversationSummaryModel? value)
    {
        if (value != null && value.ConversationId.HasValue)
        {
            _navigationService.SelectConversation(value.ConversationId.Value);
        }
    }

    partial void OnSelectedFilterChanged(ConversationListFilter value)
    {
        RefreshFilteredConversations(_navigationService.ActiveLeftRailTarget.CurrentValue);
    }

    /// <summary>Row click in an ItemsRepeater-backed list (no ListBox SelectedItem).</summary>
    [RelayCommand]
    private void SelectConversation(ConversationSummaryModel? conversation)
    {
        if (conversation is { ConversationId: not null })
        {
            _navigationService.SelectConversation(conversation.ConversationId.Value);
        }
    }

    /// <summary>Filter icon buttons — All / Direct / Groups.</summary>
    [RelayCommand]
    private void SetFilter(ConversationListFilter filter)
    {
        SelectedFilter = filter;
    }

    private void ApplySelectionFlags()
    {
        var selectedId = _navigationService.SelectedConversationId.CurrentValue;
        lock (_lock)
        {
            foreach (var c in _conversationList)
            {
                c.IsSelected = selectedId is not null && c.ConversationId == selectedId;
            }
        }
    }

    /// <summary>[ + person ] — opens the Add Connection dialog.</summary>
    [RelayCommand]
    private async Task OpenConnectOnRelayAsync()
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        try
        {
            var result = await _windowManager
                .ShowDialogAsync<AddConnectionDialogViewModel, Percolator.Desktop.Features.Transports.Models.AddConnectionDialogParams, AddConnectionDialogResult>(
                    new Percolator.Desktop.Features.Transports.Models.AddConnectionDialogParams(persona.IdentityId))
                .ConfigureAwait(true);
            if (result != null && result.Status == Percolator.Desktop.Features.Transports.Models.OutboundConnectionStatus.RelayAdded)
            {
                await _relayStateService.LoadRelaysForPersonaAsync(persona.IdentityId).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open Add Connection dialog from chats sidebar");
        }
    }

    /// <summary>[ + group ] — opens the Group Creation dialog seeded with this relay.</summary>
    [RelayCommand]
    private async Task OpenCreateGroupOnRelayAsync()
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        try
        {
            await _windowManager
                .ShowDialogAsync<GroupCreationDialogViewModel, GroupCreationDialogParameter, GroupCreationDialogResult>(
                    new GroupCreationDialogParameter(persona.IdentityId, SelectedRelayId))
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open Group Creation dialog from chats sidebar");
        }
    }

    /// <summary>
    /// Context-menu [ Delete Contact ] on a 1:1 row — confirms, then atomically shreds the
    /// contact, its channel, messages, and wire state. Key pins are retained so a re-added
    /// contact cannot silently swap identity keys ([DESK-11]).
    /// </summary>
    [RelayCommand]
    private async Task DeletePeerAsync(ConversationSummaryModel? conversation, System.Threading.CancellationToken ct)
    {
        if (conversation is null || conversation.Kind != ConversationChannelKind.Direct)
        {
            return;
        }

        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        var confirm = await _dialogService.ShowAsync(new DialogRequest(
            "Delete Contact",
            $"Remove {conversation.DisplayName} and erase the conversation and all wire state on this device? The contact's identity key stays pinned so a re-added contact can't silently swap keys.",
            "Delete Contact",
            "Cancel"), ct).ConfigureAwait(true);
        if (confirm != DialogResult.Primary)
        {
            return;
        }

        var result = await _peerDeletionWorkflow
            .DeletePeerAsync(persona.IdentityId, conversation.PeerOrGroupId, ct)
            .ConfigureAwait(true);
        if (result.IsFailure)
        {
            _logger.LogWarning("Delete Contact failed for {PeerId}: {Error}", conversation.PeerOrGroupId, result.Error.Description);
        }
    }

    /// <summary>
    /// Context-menu [ Contact Info / Group Info ] — opens the inspector for the row's
    /// target. Selection MUST change before <see cref="IShellNavigationStateService.OpenInspector"/>:
    /// the inspector closes whenever <c>SelectedConversationId</c> changes while open, so
    /// opening first would instantly close it again.
    /// </summary>
    [RelayCommand]
    private void OpenConversationInspector(ConversationSummaryModel? conversation)
    {
        if (conversation?.ConversationId is not { } channelId)
        {
            return;
        }

        _navigationService.SelectConversation(channelId);
        _navigationService.OpenInspector(conversation.Kind == ConversationChannelKind.Group
            ? new InspectorTarget(InspectorTargetKind.Group, new PublicIdentityId(channelId.Value))
            : new InspectorTarget(InspectorTargetKind.DirectPeer, conversation.PeerOrGroupId));
    }

    /// <summary>Context-menu [ Pin / Unpin ] — persists via <see cref="IConversationPinStateService"/>;
    /// <c>ConversationStateService</c> flips the canonical flag and re-sorts on the event.</summary>
    [RelayCommand]
    private async Task ToggleConversationPinAsync(ConversationSummaryModel? conversation, System.Threading.CancellationToken ct)
    {
        if (conversation?.ConversationId is not { } channelId)
        {
            return;
        }

        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        await _pinState.SetPinnedAsync(
            persona.IdentityId,
            channelId,
            !conversation.IsPinned,
            ct).ConfigureAwait(true);
    }

    /// <summary>Context-menu [ Mute / Unmute ] — quick-toggle between Off and Always;
    /// finer presets live on the inspector's mute combo.</summary>
    [RelayCommand]
    private async Task ToggleConversationMuteAsync(ConversationSummaryModel? conversation, System.Threading.CancellationToken ct)
    {
        if (conversation?.ConversationId is not { } channelId)
        {
            return;
        }

        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        await _muteState.SetMuteAsync(
            persona.IdentityId,
            channelId,
            conversation.IsMuted ? MuteDurationPreset.Off : MuteDurationPreset.Always,
            _timeProvider.GetUtcNow(),
            ct).ConfigureAwait(true);
    }

    /// <summary>Context-menu [ Clear History ] — erases the local message view for either
    /// row kind; the contact / membership stays.</summary>
    [RelayCommand]
    private async Task ClearConversationHistoryAsync(ConversationSummaryModel? conversation, System.Threading.CancellationToken ct)
    {
        if (conversation?.ConversationId is not { } channelId)
        {
            return;
        }

        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        var confirm = await _dialogService.ShowAsync(new DialogRequest(
            "Clear History",
            $"Erase all messages in {conversation.DisplayName} on this device? The conversation stays.",
            "Clear History",
            "Cancel"), ct).ConfigureAwait(true);
        if (confirm != DialogResult.Primary)
        {
            return;
        }

        var result = await _inspectorActions
            .ClearChannelHistoryAsync(persona.IdentityId, channelId, ct)
            .ConfigureAwait(true);
        if (result.IsFailure)
        {
            _logger.LogWarning("Clear History failed for channel {ChannelId}: {Error}", channelId.Value, result.Error.Description);
        }
    }

    /// <summary>Context-menu [ Leave Group ] — self-eviction mirroring the inspector's
    /// Leave Group; publishes GroupMemberRemoved so session/draft teardown fires.</summary>
    [RelayCommand]
    private async Task LeaveGroupAsync(ConversationSummaryModel? conversation, System.Threading.CancellationToken ct)
    {
        if (conversation is null || conversation.Kind != ConversationChannelKind.Group
            || conversation.ConversationId is not { } channelId)
        {
            return;
        }

        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        var confirm = await _dialogService.ShowAsync(new DialogRequest(
            "Leave Group",
            $"Leave {conversation.DisplayName}? You will no longer receive its messages.",
            "Leave Group",
            "Cancel"), ct).ConfigureAwait(true);
        if (confirm != DialogResult.Primary)
        {
            return;
        }

        var result = await _inspectorActions
            .EvictGroupMemberAsync(channelId, persona.IdentityId, persona.IdentityId, ct)
            .ConfigureAwait(true);
        if (result.IsFailure)
        {
            _logger.LogWarning("Leave Group failed for channel {ChannelId}: {Error}", channelId.Value, result.Error.Description);
        }
    }

    private void UpdateHeaderTitle(LeftRailTarget target)
    {
        if (target is LeftRailTarget.RelayTarget relayTarget)
        {
            var relay = _relayStateService.Relays.FirstOrDefault(r => r.RelayIdentityId == relayTarget.RelayIdentityId);
            HeaderTitle = relay != null ? relay.DisplayName : "Relayed Chats";
            SelectedRelayId = relayTarget.RelayIdentityId;
            SelectedRelayEndpoint = relay?.Endpoint;
            ShowRelayEndpoint = relay != null && relay.DisplayName != relay.Endpoint.Value;
            OnPropertyChanged(nameof(SelectedRelayEndpoint));
            HasSelectedRelay = true;
        }
        else
        {
            HeaderTitle = "Percolator";
            SelectedRelayId = null;
            SelectedRelayEndpoint = null;
            ShowRelayEndpoint = false;
            OnPropertyChanged(nameof(SelectedRelayEndpoint));
            HasSelectedRelay = false;
        }
    }

    private void RefreshFilteredConversations(LeftRailTarget target)
    {
        var all = _conversationStateService.Conversations.ToList();

        List<ConversationSummaryModel> desired;
        if (target is LeftRailTarget.RelayTarget relayTarget)
        {
            desired = all
                .Where(c => c.RelayId == relayTarget.RelayIdentityId)
                .Where(c => SelectedFilter switch
                {
                    ConversationListFilter.Direct => c.Kind == ConversationChannelKind.Direct,
                    ConversationListFilter.Groups => c.Kind == ConversationChannelKind.Group,
                    _ => true,
                })
                .ToList();
        }
        else
        {
            desired = new List<ConversationSummaryModel>();
        }

        lock (_lock)
        {
            ObservableListDiff.SyncInPlace(
                _conversationList,
                desired,
                c => (c.Kind, c.ConversationId, c.PeerOrGroupId, c.RelayId));
        }

        VisibleCount = desired.Count;
        ApplySelectionFlags();
    }
}
