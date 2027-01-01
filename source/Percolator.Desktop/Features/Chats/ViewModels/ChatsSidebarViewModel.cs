// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Application.Connections;
using Percolator.Desktop.Common.Behaviors;
using Percolator.Desktop.Common.Collections;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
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
/// Renders pinned DIRECT MESSAGES and GROUPS sections scoped to the relay selected on the
/// Left Rail, plus zero-relay and empty-relay onboarding states ([DESK-08], [VIEW-001]).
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
    private readonly IDesktopSettingsRepository _settings;
    private readonly IInspectorActionService _inspectorActions;
    private readonly IConversationMuteStateService _muteState;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ChatsSidebarViewModel> _logger;

    private readonly ObservableList<ConversationSummaryModel> _directList = new();
    private readonly ObservableList<ConversationSummaryModel> _groupList = new();
    private readonly object _lock = new();
    private RelayChatOrderDto? _chatOrder;

    [ObservableProperty]
    private string _headerTitle = "Percolator";

    [ObservableProperty]
    private ConversationSummaryModel? _selectedConversation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDirectConversations))]
    [NotifyPropertyChangedFor(nameof(HasAnyConversations))]
    private int _directCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroupConversations))]
    [NotifyPropertyChangedFor(nameof(HasAnyConversations))]
    private int _groupCount;

    /// <summary>True when a relay is selected on the Left Rail — sections only render then.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoRelaySelected))]
    private bool _hasSelectedRelay;

    [ObservableProperty]
    private bool _isDirectSectionExpanded = true;

    [ObservableProperty]
    private bool _isGroupsSectionExpanded = true;

    /// <summary>Selected relay id backing the section filters (null when Left Rail is None).</summary>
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
        IDesktopSettingsRepository settings,
        IInspectorActionService inspectorActions,
        IConversationMuteStateService muteState,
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
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _inspectorActions = inspectorActions ?? throw new ArgumentNullException(nameof(inspectorActions));
        _muteState = muteState ?? throw new ArgumentNullException(nameof(muteState));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var directView = _directList.CreateView(x => x);
        DirectConversations = SynchronizationContext.Current != null
            ? directView.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : directView.ToNotifyCollectionChanged();
        DirectConversations.AddTo(ref Bag);
        directView.AddTo(ref Bag);

        var groupView = _groupList.CreateView(x => x);
        GroupConversations = SynchronizationContext.Current != null
            ? groupView.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : groupView.ToNotifyCollectionChanged();
        GroupConversations.AddTo(ref Bag);
        groupView.AddTo(ref Bag);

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
                    var match = _directList.FirstOrDefault(c => c.ConversationId == channelId)
                                ?? _groupList.FirstOrDefault(c => c.ConversationId == channelId);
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
    /// Synchronized collection of relayed 1:1 conversations on the selected relay ([VM-019]).
    /// </summary>
    public INotifyCollectionChangedSynchronizedViewList<ConversationSummaryModel> DirectConversations { get; }

    /// <summary>
    /// Synchronized collection of group channels hosted on the selected relay ([VM-019]).
    /// </summary>
    public INotifyCollectionChangedSynchronizedViewList<ConversationSummaryModel> GroupConversations { get; }

    public bool HasDirectConversations => DirectCount > 0;
    public bool HasGroupConversations => GroupCount > 0;
    public bool HasAnyConversations => HasDirectConversations || HasGroupConversations;
    public bool HasNoRelaySelected => !HasSelectedRelay;

    partial void OnSelectedConversationChanged(ConversationSummaryModel? value)
    {
        if (value != null && value.ConversationId.HasValue)
        {
            _navigationService.SelectConversation(value.ConversationId.Value);
        }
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

    private void ApplySelectionFlags()
    {
        var selectedId = _navigationService.SelectedConversationId.CurrentValue;
        lock (_lock)
        {
            foreach (var c in _directList)
            {
                c.IsSelected = selectedId is not null && c.ConversationId == selectedId;
            }
            foreach (var c in _groupList)
            {
                c.IsSelected = selectedId is not null && c.ConversationId == selectedId;
            }
        }
    }

    /// <summary>[ + ] on DIRECT MESSAGES — opens the Add Connection dialog.</summary>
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

    /// <summary>[ + ] on GROUPS — opens the Group Creation dialog seeded with this relay.</summary>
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
            _chatOrder = null;
            _ = RefreshChatOrderAsync();
        }
        else
        {
            HeaderTitle = "Percolator";
            SelectedRelayId = null;
            SelectedRelayEndpoint = null;
            ShowRelayEndpoint = false;
            OnPropertyChanged(nameof(SelectedRelayEndpoint));
            HasSelectedRelay = false;
            _chatOrder = null;
        }
    }

    /// <summary>
    /// Loads the persisted per-section conversation ordering for the selected
    /// (persona, relay) pair, then re-projects the lists ([DESK-13]).
    /// </summary>
    private async Task RefreshChatOrderAsync()
    {
        var persona = _currentPersonaService.CurrentPersona;
        var relayId = SelectedRelayId;
        if (persona is null || !persona.IdentityId.IsValid || relayId is null)
        {
            return;
        }

        RelayChatOrderDto? order;
        try
        {
            var json = await _settings
                .GetAppSettingAsync(SidebarLayoutKeys.Chats(persona.IdentityId, relayId.Value))
                .ConfigureAwait(false);
            order = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<RelayChatOrderDto>(json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read persisted chat ordering for relay {RelayId}", relayId.Value);
            order = null;
        }

        // A relay switch during the load must not apply the previous relay's ordering.
        if (!Equals(SelectedRelayId, relayId))
        {
            return;
        }

        _chatOrder = order;
        RefreshFilteredConversations(_navigationService.ActiveLeftRailTarget.CurrentValue);
    }

    /// <summary>
    /// Orders conversations by their index in the persisted order list first; items absent
    /// from the persisted order sort by <see cref="ConversationSummaryModel.LastActivityUtc"/>
    /// descending after all ordered items ([DESK-13]).
    /// </summary>
    private static List<ConversationSummaryModel> ApplyPersistedOrder(
        List<ConversationSummaryModel> items,
        IReadOnlyList<Guid>? persistedOrder)
    {
        if (persistedOrder is not { Count: > 0 })
        {
            return items;
        }

        var rank = new Dictionary<Guid, int>(persistedOrder.Count);
        for (var i = 0; i < persistedOrder.Count; i++)
        {
            rank[persistedOrder[i]] = i;
        }

        return items
            .OrderBy(c => c.ConversationId is { } id && rank.TryGetValue(id.Value, out var r) ? r : int.MaxValue)
            .ThenByDescending(c => c.LastActivityUtc)
            .ToList();
    }

    /// <summary>
    /// Drag-and-drop reorder within the DIRECT MESSAGES section; persists the full ordering.
    /// </summary>
    public async Task ReorderDirectConversationAsync(int fromIndex, int toIndex, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (fromIndex < 0 || fromIndex >= _directList.Count
                || toIndex < 0 || toIndex >= _directList.Count
                || fromIndex == toIndex)
            {
                return;
            }

            _directList.Move(fromIndex, toIndex);
        }

        await PersistChatOrderAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Drag-and-drop reorder within the GROUPS section; persists the full ordering.
    /// </summary>
    public async Task ReorderGroupConversationAsync(int fromIndex, int toIndex, CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (fromIndex < 0 || fromIndex >= _groupList.Count
                || toIndex < 0 || toIndex >= _groupList.Count
                || fromIndex == toIndex)
            {
                return;
            }

            _groupList.Move(fromIndex, toIndex);
        }

        await PersistChatOrderAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Drop target for <c>SidebarDragDropBehavior</c> on conversation rows — translates
    /// (source, target, zone) into a section-scoped reorder.
    /// </summary>
    [RelayCommand]
    private async Task DropConversationAsync(SidebarDropCommandArgs? args, CancellationToken ct)
    {
        if (args?.Source is not ConversationSummaryModel source
            || args.Target is not ConversationSummaryModel target
            || ReferenceEquals(source, target)
            || source.Kind != target.Kind)
        {
            return;
        }

        int from;
        int to;
        lock (_lock)
        {
            var list = source.Kind == ConversationChannelKind.Direct ? _directList : _groupList;
            from = list.IndexOf(source);
            var targetIndex = list.IndexOf(target);
            if (from < 0 || targetIndex < 0)
            {
                return;
            }

            to = args.Zone == SidebarDropZone.Before
                ? (from < targetIndex ? targetIndex - 1 : targetIndex)
                : (from < targetIndex ? targetIndex : targetIndex + 1);
        }

        if (source.Kind == ConversationChannelKind.Direct)
        {
            await ReorderDirectConversationAsync(from, to, ct).ConfigureAwait(true);
        }
        else
        {
            await ReorderGroupConversationAsync(from, to, ct).ConfigureAwait(true);
        }
    }

    private async Task PersistChatOrderAsync(CancellationToken ct)
    {
        var persona = _currentPersonaService.CurrentPersona;
        var relayId = SelectedRelayId;
        if (persona is null || !persona.IdentityId.IsValid || relayId is null)
        {
            return;
        }

        RelayChatOrderDto dto;
        lock (_lock)
        {
            dto = new RelayChatOrderDto(
                _directList.Where(c => c.ConversationId is { }).Select(c => c.ConversationId!.Value.Value).ToList(),
                _groupList.Where(c => c.ConversationId is { }).Select(c => c.ConversationId!.Value.Value).ToList());
        }

        _chatOrder = dto;
        try
        {
            await _settings.SetAppSettingAsync(
                SidebarLayoutKeys.Chats(persona.IdentityId, relayId.Value),
                JsonSerializer.Serialize(dto),
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist chat ordering for relay {RelayId}", relayId.Value);
        }
    }

    private void RefreshFilteredConversations(LeftRailTarget target)
    {
        var all = _conversationStateService.Conversations.ToList();

        List<ConversationSummaryModel> direct;
        List<ConversationSummaryModel> groups;
        if (target is LeftRailTarget.RelayTarget relayTarget)
        {
            direct = ApplyPersistedOrder(
                all.Where(c => c.Kind == ConversationChannelKind.Direct && c.RelayId == relayTarget.RelayIdentityId).ToList(),
                _chatOrder?.DirectChannelIds);
            groups = ApplyPersistedOrder(
                all.Where(c => c.Kind == ConversationChannelKind.Group && c.RelayId == relayTarget.RelayIdentityId).ToList(),
                _chatOrder?.GroupChannelIds);
        }
        else
        {
            direct = new List<ConversationSummaryModel>();
            groups = new List<ConversationSummaryModel>();
        }

        lock (_lock)
        {
            // ConversationId is null for pending-outbound rows — key on the full identity tuple.
            ObservableListDiff.SyncInPlace(_directList, direct, c => (c.Kind, c.ConversationId, c.PeerOrGroupId, c.RelayId));
            ObservableListDiff.SyncInPlace(_groupList, groups, c => (c.Kind, c.ConversationId, c.PeerOrGroupId, c.RelayId));
        }

        DirectCount = direct.Count;
        GroupCount = groups.Count;
        ApplySelectionFlags();
    }
}
