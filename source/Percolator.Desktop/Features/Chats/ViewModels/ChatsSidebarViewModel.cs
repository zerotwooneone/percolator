// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.ViewModels;

using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Application.Connections;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Desktop.ViewModels;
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
    private readonly ILogger<ChatsSidebarViewModel> _logger;

    private readonly ObservableList<ConversationSummaryModel> _directList = new();
    private readonly ObservableList<ConversationSummaryModel> _groupList = new();
    private readonly object _lock = new();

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

    public ChatsSidebarViewModel(
        IShellNavigationStateService navigationService,
        IConversationStateService conversationStateService,
        IRelayStateService relayStateService,
        ICurrentPersonaService currentPersonaService,
        IWindowManager windowManager,
        IDialogService dialogService,
        IPeerDeletionWorkflow peerDeletionWorkflow,
        ILogger<ChatsSidebarViewModel> logger)
    {
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _conversationStateService = conversationStateService ?? throw new ArgumentNullException(nameof(conversationStateService));
        _relayStateService = relayStateService ?? throw new ArgumentNullException(nameof(relayStateService));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _peerDeletionWorkflow = peerDeletionWorkflow ?? throw new ArgumentNullException(nameof(peerDeletionWorkflow));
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

    /// <summary>[ + ] on DIRECT MESSAGES — opens the Add Connection dialog.</summary>
    [RelayCommand]
    private async Task OpenConnectOnRelayAsync()
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        try
        {
            var result = await _windowManager
                .ShowDialogAsync<AddConnectionDialogViewModel, PublicIdentityId, AddConnectionDialogResult>(persona.IdentityId)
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

    private void UpdateHeaderTitle(LeftRailTarget target)
    {
        if (target is LeftRailTarget.RelayTarget relayTarget)
        {
            var relay = _relayStateService.Relays.FirstOrDefault(r => r.RelayIdentityId == relayTarget.RelayIdentityId);
            HeaderTitle = relay != null ? relay.DisplayName : "Relayed Chats";
            SelectedRelayId = relayTarget.RelayIdentityId;
            SelectedRelayEndpoint = relay?.Endpoint;
            OnPropertyChanged(nameof(SelectedRelayEndpoint));
            HasSelectedRelay = true;
        }
        else
        {
            HeaderTitle = "Percolator";
            SelectedRelayId = null;
            SelectedRelayEndpoint = null;
            OnPropertyChanged(nameof(SelectedRelayEndpoint));
            HasSelectedRelay = false;
        }
    }

    private void RefreshFilteredConversations(LeftRailTarget target)
    {
        var all = _conversationStateService.Conversations.ToList();

        List<ConversationSummaryModel> direct;
        List<ConversationSummaryModel> groups;
        if (target is LeftRailTarget.RelayTarget relayTarget)
        {
            direct = all
                .Where(c => c.Kind == ConversationChannelKind.Direct && c.RelayId == relayTarget.RelayIdentityId)
                .ToList();
            groups = all
                .Where(c => c.Kind == ConversationChannelKind.Group && c.RelayId == relayTarget.RelayIdentityId)
                .ToList();
        }
        else
        {
            direct = new List<ConversationSummaryModel>();
            groups = new List<ConversationSummaryModel>();
        }

        lock (_lock)
        {
            _directList.Clear();
            foreach (var item in direct)
            {
                _directList.Add(item);
            }

            _groupList.Clear();
            foreach (var item in groups)
            {
                _groupList.Add(item);
            }
        }

        DirectCount = direct.Count;
        GroupCount = groups.Count;
    }
}
