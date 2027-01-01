// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Shell.ViewModels;

using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Shell.Services;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Desktop.ViewModels;
using R3;

/// <summary>
/// ViewModel for the DESK-01 / CONN-11 responsive 3-pane shell frame. Owns transient shell-view state
/// (drawer open/closed, active conversation header) and composes the Left Rail and Chats sidebars ([DESK-05], [DESK-06]).
/// </summary>
public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IShellNavigationStateService _navigationService;
    private readonly ISessionScopeFactory _sessionScopeFactory;
    private readonly IWindowManager _windowManager;
    private readonly IWindowHandoffCoordinator _handoffCoordinator;
    private readonly IRelayStateService _relayStateService;
    private readonly IShareInvitationLauncher _shareInvitationLauncher;
    private readonly ILogger<MainWindowViewModel> _logger;

    /// <summary>
    /// ViewModel governing the 72px fixed Left Rail navigation sidebar ([DESK-05]).
    /// </summary>
    public TransportsSidebarViewModel TransportsSidebar { get; }

    /// <summary>
    /// ViewModel governing the 240px contextual right sidebar chats directory ([DESK-06]).
    /// </summary>
    public ChatsSidebarViewModel ChatsSidebar { get; }

    /// <summary>Right-anchored 3-variant inspector drawer ([DESK-12]).</summary>
    public Percolator.Desktop.Features.Inspector.ViewModels.ProfileInspectorViewModel Inspector { get; }

    /// <summary>In-window Pending Requests review pane ([SYS-CONTACT-CONSENT-GATE]).</summary>
    public Percolator.Desktop.Features.Transports.ViewModels.PendingRequestsPanelViewModel PendingRequests { get; }

    /// <summary>
    /// Active conversation ViewModel resolved from the LRU session scope factory ([DEC-LRU-SESSION-SCOPES], [DESK-07]).
    /// Null when no conversation is currently selected.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcomeVisible))]
    private ChatViewModel? _currentChat;

    /// <summary>True when the main pane shows the Pending Requests surface.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcomeVisible))]
    private bool _isPendingRequestsVisible;

    /// <summary>True when neither a conversation nor the Pending Requests pane is active.</summary>
    public bool IsWelcomeVisible => CurrentChat == null && !IsPendingRequestsVisible;

    /// <summary>
    /// Two-way bound to the right-anchored inspector <c>SplitView.IsPaneOpen</c>.
    /// </summary>
    [ObservableProperty]
    private bool _isInspectorOpen;

    /// <summary>
    /// Two-way bound to the right sidebar <c>SplitView.IsPaneOpen</c>. The code-behind
    /// switches the pane between inline and overlay display modes at the 850px breakpoint.
    /// </summary>
    [ObservableProperty]
    private bool _isChatsSidebarOpen = true;

    // Set while a service-originated value is being applied to the bound property, so
    // the On*Changed write-back doesn't echo it to the service (stale posted emissions
    // would otherwise alternate the service state forever).
    private bool _inspectorSyncInProgress;
    private bool _chatsSidebarSyncInProgress;

    /// <summary>Header title for the active conversation; empty when none is selected.</summary>
    [ObservableProperty]
    private string _activeConversationTitle = string.Empty;

    /// <summary>
    /// Currently focused persona snapshot driving shell views and dialog orchestration
    /// (INV-DESKTOP-PRESENTATION-MODELS, VM-006).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentPersona))]
    private ActivePersonaModel? _currentPersona;

    /// <summary>True when a valid persona is currently active in the shell.</summary>
    public bool HasCurrentPersona => CurrentPersona != null && CurrentPersona.IdentityId.IsValid;

    public MainWindowViewModel(
        ICurrentPersonaService currentPersonaService,
        IShellNavigationStateService navigationService,
        ISessionScopeFactory sessionScopeFactory,
        TransportsSidebarViewModel transportsSidebar,
        ChatsSidebarViewModel chatsSidebar,
        Percolator.Desktop.Features.Inspector.ViewModels.ProfileInspectorViewModel inspector,
        Percolator.Desktop.Features.Transports.ViewModels.PendingRequestsPanelViewModel pendingRequests,
        IWindowManager windowManager,
        IWindowHandoffCoordinator handoffCoordinator,
        IRelayStateService relayStateService,
        IShareInvitationLauncher shareInvitationLauncher,
        ILogger<MainWindowViewModel> logger)
    {
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _sessionScopeFactory = sessionScopeFactory ?? throw new ArgumentNullException(nameof(sessionScopeFactory));
        TransportsSidebar = transportsSidebar ?? throw new ArgumentNullException(nameof(transportsSidebar));
        ChatsSidebar = chatsSidebar ?? throw new ArgumentNullException(nameof(chatsSidebar));
        Inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        PendingRequests = pendingRequests ?? throw new ArgumentNullException(nameof(pendingRequests));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _handoffCoordinator = handoffCoordinator ?? throw new ArgumentNullException(nameof(handoffCoordinator));
        _relayStateService = relayStateService ?? throw new ArgumentNullException(nameof(relayStateService));
        _shareInvitationLauncher = shareInvitationLauncher ?? throw new ArgumentNullException(nameof(shareInvitationLauncher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _currentPersona = _currentPersonaService.CurrentPersona;

        _currentPersonaService.CurrentPersonaChanged
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(p =>
            {
                CurrentPersona = p;
                // Resets the main pane back to Conversation alongside the chat swap.
                _navigationService.SelectConversation(null);
                CurrentChat = null;
                ActiveConversationTitle = string.Empty;
            })
            .AddTo(ref Bag);

        _navigationService.ActiveMainPane
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(pane => IsPendingRequestsVisible = pane == MainPaneKind.PendingRequests)
            .AddTo(ref Bag);

        _navigationService.IsInspectorOpen
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(isOpen =>
            {
                // Guard: mark service-originated writes so OnIsInspectorOpenChanged
                // doesn't write back — a stale posted emission would otherwise
                // re-trigger the service and ping-pong the state forever.
                _inspectorSyncInProgress = true;
                IsInspectorOpen = isOpen;
                _inspectorSyncInProgress = false;
            })
            .AddTo(ref Bag);

        _navigationService.IsChatsSidebarOpen
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(isOpen =>
            {
                // Same re-entrancy guard as the inspector subscription.
                _chatsSidebarSyncInProgress = true;
                IsChatsSidebarOpen = isOpen;
                _chatsSidebarSyncInProgress = false;
            })
            .AddTo(ref Bag);

        _navigationService.SelectedConversationId
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(channelId =>
            {
                if (channelId == null)
                {
                    CurrentChat = null;
                    ActiveConversationTitle = string.Empty;
                }
                else
                {
                    CurrentChat = _sessionScopeFactory.GetOrCreateChatViewModel(channelId.Value);
                    ActiveConversationTitle = CurrentChat.ConversationTitle;
                }
            })
            .AddTo(ref Bag);
    }


    /// <summary>Keeps the navigation service authoritative when the SplitView writes the
    /// two-way-bound property directly (pane drag, light-dismiss).</summary>
    partial void OnIsInspectorOpenChanged(bool value)
    {
        if (_inspectorSyncInProgress)
        {
            return;
        }

        if (_navigationService.IsInspectorOpen.CurrentValue != value)
        {
            _navigationService.ToggleInspector();
        }
    }

    /// <summary>Keeps the navigation service authoritative when the SplitView writes the
    /// two-way-bound property directly (pane drag, light-dismiss).</summary>
    partial void OnIsChatsSidebarOpenChanged(bool value)
    {
        if (_chatsSidebarSyncInProgress)
        {
            return;
        }

        if (_navigationService.IsChatsSidebarOpen.CurrentValue != value)
        {
            _navigationService.SetChatsSidebarOpen(value);
        }
    }

    [RelayCommand]
    private void ToggleInspector()
    {
        _navigationService.ToggleInspector();
    }

    [RelayCommand]
    private void ToggleChatsSidebar()
    {
        _navigationService.ToggleChatsSidebar();
    }

    /// <summary>Ctrl+K / Ctrl+P — opens the quick-switcher and applies the chosen target.</summary>
    [RelayCommand]
    private async Task OpenQuickSwitcherAsync(CancellationToken ct)
    {
        try
        {
            var item = await _windowManager
                .ShowDialogAsync<QuickSwitcherViewModel, Unit, QuickSwitcherItemModel?>(Unit.Default)
                .ConfigureAwait(true);
            if (item is null)
            {
                return;
            }

            switch (item.Kind)
            {
                case QuickSwitcherItemKind.Relay:
                    if (item.RelayIdentityId is { } relayId)
                    {
                        _navigationService.NavigateToRelay(relayId);
                    }

                    break;
                case QuickSwitcherItemKind.DirectChat:
                case QuickSwitcherItemKind.GroupChat:
                    if (item.RelayIdentityId is { } conversationRelayId)
                    {
                        _navigationService.NavigateToRelay(conversationRelayId);
                    }

                    if (item.ChannelId is { } channelId)
                    {
                        _navigationService.SelectConversation(channelId);
                    }

                    break;
                case QuickSwitcherItemKind.Command:
                    await ExecuteQuickCommandAsync(item.CommandId, ct).ConfigureAwait(true);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Quick-switcher failed");
        }
    }

    private async Task ExecuteQuickCommandAsync(string? commandId, CancellationToken ct)
    {
        var persona = _currentPersonaService.CurrentPersona;
        switch (commandId)
        {
            case QuickSwitcherViewModel.AddConnectionCommandId:
                if (persona is null || !persona.IdentityId.IsValid)
                {
                    return;
                }

                var result = await _windowManager
                    .ShowDialogAsync<AddConnectionDialogViewModel, Domain.Identities.PublicIdentityId, AddConnectionDialogResult>(persona.IdentityId)
                    .ConfigureAwait(true);
                if (result != null && result.Status == OutboundConnectionStatus.RelayAdded)
                {
                    await _relayStateService.LoadRelaysForPersonaAsync(persona.IdentityId, ct).ConfigureAwait(true);
                }

                break;
            case QuickSwitcherViewModel.ShareInviteCommandId:
                await _shareInvitationLauncher.ShowAsync(ct).ConfigureAwait(true);
                break;
            case QuickSwitcherViewModel.LockSessionCommandId:
                await _handoffCoordinator.LockSessionAsync(ct).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>Welcome action — opens the Add Connection dialog (Connect to Peer).</summary>
    [RelayCommand]
    private Task OpenAddConnectionAsync() =>
        TransportsSidebar.OpenAddConnectionAsync(Features.Transports.Models.AddConnectionTab.ConnectToPeer);

    /// <summary>Welcome action — opens the Add Connection dialog (Add Relay).</summary>
    [RelayCommand]
    private Task OpenAddRelayAsync() =>
        TransportsSidebar.OpenAddConnectionAsync(Features.Transports.Models.AddConnectionTab.AddRelay);

    /// <summary>Ctrl+Shift+L — secure relock back to the vault gate.</summary>
    [RelayCommand]
    private async Task LockSessionAsync(CancellationToken ct)
    {
        await _handoffCoordinator.LockSessionAsync(ct).ConfigureAwait(true);
    }
}
