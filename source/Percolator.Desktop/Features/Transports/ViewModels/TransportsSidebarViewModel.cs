// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.ViewModels;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Application.Delivery;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Startup.ViewModels;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using R3;

/// <summary>
/// ViewModel governing the 72px fixed Left Rail navigation sidebar ([DESK-05], [NAV-01]).
/// Presents Direct Messages button, active Relay list (post offices), Add Connection dialog trigger,
/// pull-based Pending Requests notification light, and Persona avatar profile trigger.
/// </summary>
public sealed partial class TransportsSidebarViewModel : ViewModelBase
{
    private readonly IShellNavigationStateService _navigationService;
    private readonly IRelayStateService _relayStateService;
    private readonly IInboundRequestStateService _inboundRequestService;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IWindowManager _windowManager;
    private readonly ILogger<TransportsSidebarViewModel> _logger;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IRelayDeletionWorkflow _relayDeletionWorkflow;

    public TransportsSidebarViewModel(
        IShellNavigationStateService navigationService,
        IRelayStateService relayStateService,
        IInboundRequestStateService inboundRequestService,
        ICurrentPersonaService currentPersonaService,
        IWindowManager windowManager,
        ILogger<TransportsSidebarViewModel> logger,
        ILocalIdentityKeyStore identityKeyStore,
        IRelayDirectory relayDirectory,
        IRelayDeletionWorkflow relayDeletionWorkflow)
    {
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _relayStateService = relayStateService ?? throw new ArgumentNullException(nameof(relayStateService));
        _inboundRequestService = inboundRequestService ?? throw new ArgumentNullException(nameof(inboundRequestService));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _relayDeletionWorkflow = relayDeletionWorkflow ?? throw new ArgumentNullException(nameof(relayDeletionWorkflow));

        var view = _relayStateService.Relays;
        Relays = SynchronizationContext.Current != null
            ? view.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : view.ToNotifyCollectionChanged();
        Relays.AddTo(ref Bag);

        var railView = _relayStateService.RailItems;
        RailItems = SynchronizationContext.Current != null
            ? railView.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : railView.ToNotifyCollectionChanged();
        RailItems.AddTo(ref Bag);

        ActiveTarget = _navigationService.ActiveLeftRailTarget;

        _inboundRequestService.PendingCount
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(count =>
            {
                PendingRequestsCount = count;
                HasPendingRequests = count > 0;
            })
            .AddTo(ref Bag);

        _navigationService.ActiveLeftRailTarget
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(target =>
            {
                if (target is LeftRailTarget.RelayTarget relayTarget)
                {
                    var match = Relays.FirstOrDefault(r => r.RelayIdentityId == relayTarget.RelayIdentityId);
                    if (!ReferenceEquals(_selectedRelay, match))
                    {
                        _selectedRelay = match;
                        OnPropertyChanged(nameof(SelectedRelay));
                    }
                }
                else
                {
                    if (_selectedRelay != null)
                    {
                        _selectedRelay = null;
                        OnPropertyChanged(nameof(SelectedRelay));
                    }
                }
            })
            .AddTo(ref Bag);

        _currentPersona = _currentPersonaService.CurrentPersona;
        _currentPersonaService.CurrentPersonaChanged
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(p => CurrentPersona = p)
            .AddTo(ref Bag);

        _activePersonas = _currentPersonaService.ActivePersonas.ToList();
        _currentPersonaService.ActivePersonasChanged
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(ApplyActivePersonasSnapshot)
            .AddTo(ref Bag);
        RefreshPersonaSwitcherState();
    }

    /// <summary>
    /// Thread-safe synchronized projection of registered relays for UI collection binding ([VM-019]).
    /// </summary>
    public INotifyCollectionChangedSynchronizedViewList<RelayChannelModel> Relays { get; }

    /// <summary>
    /// Root Left-Rail slots (relay tiles and collapsible folders) in display order ([DESK-13]).
    /// </summary>
    public INotifyCollectionChangedSynchronizedViewList<RelayRailItemModel> RailItems { get; }

    /// <summary>
    /// Live stream of active left rail navigation target.
    /// </summary>
    public ReadOnlyReactiveProperty<LeftRailTarget> ActiveTarget { get; }

    /// <summary>
    /// Total count of staged inbound requests awaiting review.
    /// </summary>
    [ObservableProperty]
    private int _pendingRequestsCount;

    /// <summary>
    /// True when pending requests exist (drives the Left Rail indicator light).
    /// </summary>
    [ObservableProperty]
    private bool _hasPendingRequests;

    [ObservableProperty]
    private RelayChannelModel? _selectedRelay;

    partial void OnSelectedRelayChanged(RelayChannelModel? value)
    {
        if (value != null)
        {
            _navigationService.NavigateLeftRail(LeftRailTarget.Relay(value.RelayIdentityId));
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentPersona))]
    private ActivePersonaModel? _currentPersona;

    /// <summary>True when a valid persona is currently active.</summary>
    public bool HasCurrentPersona => CurrentPersona != null && CurrentPersona.IdentityId.IsValid;

    partial void OnCurrentPersonaChanged(ActivePersonaModel? value) => RefreshPersonaSwitcherState();

    /// <summary>Snapshot of all launched personas for the multi-persona switcher flyout.</summary>
    [ObservableProperty]
    private IReadOnlyList<ActivePersonaModel> _activePersonas = Array.Empty<ActivePersonaModel>();

    /// <summary>True when more than one persona is launched (enables the switcher badge).</summary>
    [ObservableProperty]
    private bool _hasMultipleActivePersonas;

    /// <summary>Aggregate unread count across all non-current personas (switcher badge).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOtherPersonasUnread))]
    private int _otherPersonasUnreadCount;

    /// <summary>True when any non-current persona has unread conversations.</summary>
    public bool HasOtherPersonasUnread => OtherPersonasUnreadCount > 0;

    private void ApplyActivePersonasSnapshot(IReadOnlyList<ActivePersonaModel> snapshot)
    {
        ActivePersonas = snapshot;
        RefreshPersonaSwitcherState();

        // Persona field updates (profile publish, unread) do not re-fire CurrentPersonaChanged —
        // re-resolve the current persona from the snapshot.
        if (CurrentPersona is { } current)
        {
            var refreshed = snapshot.FirstOrDefault(p => p.IdentityId == current.IdentityId);
            if (refreshed is not null && refreshed != current)
            {
                CurrentPersona = refreshed;
            }
        }
    }

    private void RefreshPersonaSwitcherState()
    {
        HasMultipleActivePersonas = ActivePersonas.Count > 1;
        OtherPersonasUnreadCount = ActivePersonas
            .Where(p => p.IdentityId != CurrentPersona?.IdentityId)
            .Sum(p => p.UnreadCount);
    }

    /// <summary>
    /// Switches left rail selection to the specified relay channel ([NAV-01]).
    /// </summary>
    [RelayCommand]
    public void SelectRelay(PublicIdentityId relayIdentityId)
    {
        if (!relayIdentityId.IsValid) return;
        var match = Relays.FirstOrDefault(r => r.RelayIdentityId == relayIdentityId);
        SelectedRelay = match;
        _navigationService.NavigateLeftRail(LeftRailTarget.Relay(relayIdentityId));
    }

    /// <summary>
    /// Opens the relay-variant inspector drawer for the specified relay tile ([DESK-12]).
    /// </summary>
    [RelayCommand]
    public void OpenRelayInspector(RelayChannelModel? relay)
    {
        if (relay is null || !relay.RelayIdentityId.IsValid) return;
        _navigationService.OpenInspector(new InspectorTarget(InspectorTargetKind.Relay, relay.RelayIdentityId));
    }

    /// <summary>Toggles a Left-Rail folder's expanded/collapsed state and persists it ([DESK-13]).</summary>
    [RelayCommand]
    public async Task ToggleFolderExpandedAsync(RelayFolderModel? folder)
    {
        if (folder is null || !TryGetPersona(out var personaId)) return;
        await _relayStateService
            .SetFolderExpandedAsync(personaId, folder.FolderId, !folder.IsExpanded)
            .ConfigureAwait(true);
    }

    /// <summary>Enters inline rename mode on a folder header ([DESK-13]).</summary>
    [RelayCommand]
    public void BeginRenameFolder(RelayFolderModel? folder)
    {
        if (folder is null) return;
        folder.EditName = folder.Name;
        folder.IsRenaming = true;
    }

    /// <summary>Commits the inline folder rename (Enter) ([DESK-13]).</summary>
    [RelayCommand]
    public async Task CommitRenameFolderAsync(RelayFolderModel? folder)
    {
        if (folder is null) return;
        folder.IsRenaming = false;
        if (!TryGetPersona(out var personaId)) return;
        await _relayStateService
            .RenameFolderAsync(personaId, folder.FolderId, folder.EditName)
            .ConfigureAwait(true);
    }

    /// <summary>Cancels the inline folder rename (Escape) ([DESK-13]).</summary>
    [RelayCommand]
    public void CancelRenameFolder(RelayFolderModel? folder)
    {
        if (folder is null) return;
        folder.IsRenaming = false;
        folder.EditName = folder.Name;
    }

    /// <summary>Dissolves a folder, splicing member relays back into the root slot order ([DESK-13]).</summary>
    [RelayCommand]
    public async Task UngroupFolderAsync(RelayFolderModel? folder)
    {
        if (folder is null || !TryGetPersona(out var personaId)) return;
        await _relayStateService
            .UngroupFolderAsync(personaId, folder.FolderId)
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Drop handler for <c>SidebarDragDropBehavior</c> on Left-Rail items — translates
    /// (source, target, zone) into reorder / group / folder-move / extract service calls ([DESK-13]).
    /// </summary>
    [RelayCommand]
    public async Task DropRailItemAsync(Percolator.Desktop.Common.Behaviors.SidebarDropCommandArgs? args)
    {
        if (args?.Source is not RelayRailItemModel source
            || args.Target is not RelayRailItemModel target
            || ReferenceEquals(source, target)
            || !TryGetPersona(out var personaId))
        {
            return;
        }

        var rail = RailItems.ToList();
        var sourceRelay = source as RelayChannelModel;
        var targetRelay = target as RelayChannelModel;
        var targetFolder = target as RelayFolderModel
            ?? rail.OfType<RelayFolderModel>().FirstOrDefault(f => targetRelay is not null && f.Relays.Contains(targetRelay));
        var targetMember = targetFolder is not null && targetRelay is not null && targetFolder.Relays.Contains(targetRelay)
            ? targetRelay
            : null;

        switch (args.Zone)
        {
            case Percolator.Desktop.Common.Behaviors.SidebarDropZone.Into:
            {
                // Folders cannot nest inside folders.
                if (sourceRelay is null) return;
                if (targetFolder is not null)
                {
                    await _relayStateService
                        .MoveRelayIntoFolderAsync(personaId, sourceRelay.RelayIdentityId, targetFolder.FolderId)
                        .ConfigureAwait(true);
                }
                else if (targetRelay is not null)
                {
                    await _relayStateService
                        .GroupRelaysIntoFolderAsync(personaId, targetRelay.RelayIdentityId, sourceRelay.RelayIdentityId)
                        .ConfigureAwait(true);
                }
                return;
            }
            case Percolator.Desktop.Common.Behaviors.SidebarDropZone.Before:
            case Percolator.Desktop.Common.Behaviors.SidebarDropZone.After:
            {
                if (targetMember is not null && targetFolder is not null)
                {
                    // Drop on a folder member → move into the folder at the member's position.
                    if (sourceRelay is null) return;
                    var memberIndex = targetFolder.Relays.IndexOf(targetMember)
                        + (args.Zone == Percolator.Desktop.Common.Behaviors.SidebarDropZone.After ? 1 : 0);
                    await _relayStateService
                        .MoveRelayIntoFolderAsync(personaId, sourceRelay.RelayIdentityId, targetFolder.FolderId, memberIndex)
                        .ConfigureAwait(true);
                    return;
                }

                var targetRootIndex = rail.IndexOf(target);
                if (targetRootIndex < 0) return;
                var insertIndex = args.Zone == Percolator.Desktop.Common.Behaviors.SidebarDropZone.After
                    ? targetRootIndex + 1
                    : targetRootIndex;

                if (sourceRelay is not null && !rail.Contains(source))
                {
                    // Source is a folder member → extract to the root slot position.
                    await _relayStateService
                        .ExtractRelayFromFolderAsync(personaId, sourceRelay.RelayIdentityId, insertIndex)
                        .ConfigureAwait(true);
                    return;
                }

                var fromIndex = rail.IndexOf(source);
                if (fromIndex < 0) return;
                // Removing the source slot shifts a later insert position down by one.
                var toIndex = fromIndex < insertIndex ? insertIndex - 1 : insertIndex;
                await _relayStateService
                    .ReorderRailSlotsAsync(personaId, fromIndex, toIndex)
                    .ConfigureAwait(true);
                return;
            }
        }
    }

    private bool TryGetPersona(out PublicIdentityId personaId)
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona is not null && persona.IdentityId.IsValid)
        {
            personaId = persona.IdentityId;
            return true;
        }

        personaId = default;
        return false;
    }

    /// <summary>
    /// Launches the Add Connection dialog and registers any added relay into the Left Rail ([DESK-05], Flow A).
    /// </summary>
    [RelayCommand]
    public async Task OpenAddConnectionAsync()
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        try
        {
            var result = await _windowManager.ShowDialogAsync<AddConnectionDialogViewModel, PublicIdentityId, AddConnectionDialogResult>(persona.IdentityId);
            if (result != null && result.Status == OutboundConnectionStatus.RelayAdded)
            {
                // The dialog already ran the full link workflow — just reload the rail.
                await _relayStateService.LoadRelaysForPersonaAsync(persona.IdentityId).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open Add Connection dialog");
        }
    }

    /// <summary>
    /// Launches the Pending Requests review panel ([SYS-CONTACT-CONSENT-GATE]).
    /// </summary>
    [RelayCommand]
    public async Task OpenPendingRequestsAsync()
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        try
        {
            await _windowManager.ShowDialogAsync<PendingRequestsPanelViewModel, PublicIdentityId>(persona.IdentityId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open Pending Requests panel");
        }
    }

    /// <summary>
    /// Launches the Share My Invitation dialog.
    /// </summary>
    [RelayCommand]
    public async Task OpenShareInvitationAsync()
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        try
        {
            var identityKey = await _identityKeyStore
                .GetIdentityPublicKeyAsync(persona.IdentityId)
                .ConfigureAwait(true);

            var allRelays = await _relayDirectory.ListAsync().ConfigureAwait(true);
            var linkedEntries = allRelays
                .Where(r => r.LinkedOwnerIdentityIds.Contains(persona.IdentityId))
                .ToList();
            IReadOnlyList<RelayEndpoint> linkedRelays = linkedEntries
                .Select(r => r.Endpoint)
                .Distinct()
                .ToList();
            var relaySigningKeys = new Dictionary<RelayEndpoint, IdentityKey>();
            foreach (var entry in linkedEntries)
            {
                if (entry.RelaySigningPublicKey is not null)
                {
                    relaySigningKeys.TryAdd(entry.Endpoint, entry.RelaySigningPublicKey);
                }
            }

            var dialogParams = new ShareInvitationDialogParams(
                IdentityId: persona.IdentityId,
                IdentityKey: identityKey,
                RelayEndpoint: linkedRelays.FirstOrDefault(),
                AvailableRelays: linkedRelays,
                RelaySigningKeys: relaySigningKeys);

            await _windowManager.ShowDialogAsync<ShareInvitationDialogViewModel, ShareInvitationDialogParams>(dialogParams);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open Share Invitation dialog");
        }
    }

    /// <summary>
    /// Opens the in-shell persona profile drawer (display name, bio, avatar, share invitation).
    /// </summary>
    [RelayCommand]
    public void OpenPersonaProfile()
    {
        if (!HasCurrentPersona) return;

        try
        {
            _windowManager.Show<Features.Shell.ViewModels.PersonaProfileDrawerViewModel>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open persona profile drawer");
        }
    }

    /// <summary>
    /// Context-menu [ Remove Relay ] on a Left Rail icon — "Stop using this Exchange?"
    /// confirmation, then the atomic unlink-and-shred teardown. A remote relay with no
    /// remaining bindings is unregistered entirely ([DESK-11]).
    /// </summary>
    [RelayCommand]
    public async Task RemoveRelayAsync(RelayChannelModel? relay, CancellationToken ct)
    {
        if (relay is null) return;

        var persona = _currentPersonaService.CurrentPersona;
        if (persona == null || !persona.IdentityId.IsValid) return;

        try
        {
            var result = await _windowManager
                .ShowDialogAsync<StopUsingExchangeDialogViewModel, StopUsingExchangeInput, StopUsingExchangeResult>(
                    new StopUsingExchangeInput(persona.DisplayName, relay.DisplayName, relay.IsLocalRelayHost))
                .ConfigureAwait(true);
            if (result?.Confirmed != true)
            {
                return;
            }

            var unlink = await _relayDeletionWorkflow
                .UnlinkPersonaFromRelayAsync(
                    persona.IdentityId,
                    relay.RelayIdentityId,
                    purgeOrDeleteMailbox: relay.IsLocalRelayHost && result.PurgeQueuedEnvelopes,
                    ct)
                .ConfigureAwait(true);
            if (unlink.IsFailure)
            {
                _logger.LogWarning("Remove Relay failed for {RelayId}: {Error}", relay.RelayIdentityId, unlink.Error.Description);
                return;
            }

            await _relayStateService.LoadRelaysForPersonaAsync(persona.IdentityId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove relay {RelayId}", relay.RelayIdentityId);
        }
    }

    /// <summary>
    /// Switches the active persona — the strict No-Quick-Jump rule clears the open
    /// conversation before switching ([NAV-03]).
    /// </summary>
    [RelayCommand]
    public void SwitchPersona(PublicIdentityId personaId)
    {
        if (!personaId.IsValid || personaId == CurrentPersona?.IdentityId) return;

        _navigationService.SelectConversation(null);
        _currentPersonaService.SelectPersonaById(personaId);
    }
}
