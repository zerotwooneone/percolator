// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using Percolator.Application.Delivery.Ports;

namespace Percolator.Desktop.Features.Transports.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Desktop.Common;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Connections.Events;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk.Events;
using R3;

/// <summary>
/// UI presentation service tracking configured relays (post offices) for the active persona.
/// Manages live status telemetry, Left Rail ordering with collapsible folders, and encapsulates
/// mutations behind semantic methods ([UISS-001], [UISS-005], [DESK-13]). Vault IO is fetched
/// off the UI thread; all ObservableList/[ObservableProperty] commits run on the UI thread [UISS-002].
/// </summary>
public sealed class RelayStateService : IRelayStateService
{
    private const string DefaultFolderName = "Folder";

    private readonly IPersonaRelayQueryService _personaRelayQueryService;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IRelayMailboxProvisioner _relayProvisioner;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IShellNavigationStateService _navigationService;
    private readonly IDesktopSettingsRepository _settings;
    private readonly ILogger<RelayStateService> _logger;

    private readonly ObservableList<RelayChannelModel> _relaysList = new();
    private readonly ObservableList<RelayRailItemModel> _railItems = new();
    private readonly ISynchronizedView<RelayChannelModel, RelayChannelModel> _relaysView;
    private readonly ISynchronizedView<RelayRailItemModel, RelayRailItemModel> _railItemsView;
    private readonly ReactiveProperty<int> _totalRelayUnreadCount = new(0);
    private readonly object _lock = new();

    private DisposableBag _bag;
    private PublicIdentityId? _activePersonaId;
    private bool _disposed;

    public RelayStateService(
        IPersonaRelayQueryService personaRelayQueryService,
        IRelayDirectory relayDirectory,
        IRelayMailboxProvisioner relayProvisioner,
        ICurrentPersonaService currentPersonaService,
        IShellNavigationStateService navigationService,
        IEventSubscriber eventSubscriber,
        IDesktopSettingsRepository settings,
        ILogger<RelayStateService> logger)
    {
        _personaRelayQueryService = personaRelayQueryService ?? throw new ArgumentNullException(nameof(personaRelayQueryService));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _relayProvisioner = relayProvisioner ?? throw new ArgumentNullException(nameof(relayProvisioner));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        ArgumentNullException.ThrowIfNull(eventSubscriber);
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _relaysView = _relaysList.CreateView(x => x);
        _railItemsView = _railItems.CreateView(x => x);

        if (_currentPersonaService.CurrentPersona is { } initialPersona && initialPersona.IdentityId.IsValid)
        {
            _activePersonaId = initialPersona.IdentityId;
            _ = LoadRelaysForPersonaAsync(initialPersona.IdentityId);
        }

        _currentPersonaService.CurrentPersonaChanged
            .Subscribe(persona =>
            {
                if (persona != null && persona.IdentityId.IsValid)
                {
                    _ = LoadRelaysForPersonaAsync(persona.IdentityId);
                }
                else
                {
                    // Persona cleared on an event-bus thread: marshal the observable-state
                    // commit so collection notifications stay in lockstep with mutation.
                    OnUiThread.Post(() =>
                    {
                        lock (_lock)
                        {
                            _activePersonaId = null;
                            _relaysList.Clear();
                            _railItems.Clear();
                        }
                        _navigationService.ClearLeftRailSelection();
                    });
                }
            })
            .AddTo(ref _bag);

        // Live drain telemetry upgrades the rail dot from persisted binding state to
        // stream health. Owner-scoped so a second launched persona's churn on the same
        // relay can't overwrite the active persona's dot; UI marshal keeps INPC on-thread.
        eventSubscriber.ObserveEvent<RelayConnectionStatusChangedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(evt =>
            {
                PublicIdentityId? active;
                lock (_lock)
                {
                    active = _activePersonaId;
                }

                if (active is null || evt.OwnerIdentityId != active)
                {
                    return;
                }

                UpdateRelayStatus(evt.RelayIdentityId, MapStatus(evt.Status), evt.LatencyMs);
            })
            .AddTo(ref _bag);

        // A deleted/unlinked exchange must drop off the rail immediately — the persisted
        // layout would otherwise keep rendering its tile until the next persona switch.
        eventSubscriber.ObserveEvent<PersonaRelayUnlinkedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(evt =>
            {
                PublicIdentityId? active;
                lock (_lock)
                {
                    active = _activePersonaId;
                }

                if (active is null || evt.OwnerIdentityId != active)
                {
                    return;
                }

                _ = LoadRelaysForPersonaAsync(evt.OwnerIdentityId);
            })
            .AddTo(ref _bag);
    }

    private static RelayConnectionStatus MapStatus(MailboxConnectionStatus status) => status switch
    {
        MailboxConnectionStatus.Connecting => RelayConnectionStatus.Connecting,
        MailboxConnectionStatus.Connected => RelayConnectionStatus.Connected,
        MailboxConnectionStatus.Reconnecting => RelayConnectionStatus.Reconnecting,
        MailboxConnectionStatus.Failed => RelayConnectionStatus.Failed,
        _ => RelayConnectionStatus.Disconnected
    };

    public ISynchronizedView<RelayChannelModel, RelayChannelModel> Relays => _relaysView;

    public ISynchronizedView<RelayRailItemModel, RelayRailItemModel> RailItems => _railItemsView;

    public ReadOnlyReactiveProperty<int> TotalRelayUnreadCount => _totalRelayUnreadCount;

    public async Task LoadRelaysForPersonaAsync(PublicIdentityId personaId, CancellationToken ct = default)
    {
        if (_disposed || !personaId.IsValid) return;

        _logger.LogInformation("Loading configured relays for persona {PersonaId}", personaId);

        IReadOnlyList<PersonaRelayLinkReadModel> links;
        PersonaRelayLayoutDto? layout;
        try
        {
            (links, layout) = await OffUiThread.RunAsync(async t =>
            {
                var l = await _personaRelayQueryService.GetRelayLinksForPersonaAsync(personaId, t).ConfigureAwait(false);
                var ly = await LoadLayoutAsync(personaId, t).ConfigureAwait(false);
                return (l, ly);
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load relay links for persona {PersonaId}", personaId);
            return;
        }

        // Duplicate link rows for one RelayIdentityId (multiple device bindings)
        // must collapse to a single tile — prefer the Active binding's status.
        if (links.Select(l => l.RelayIdentityId).Distinct().Count() != links.Count)
        {
            _logger.LogWarning(
                "Persona {PersonaId} has duplicate relay link rows — collapsing to one tile per RelayIdentityId",
                personaId);
            links = links
                .GroupBy(l => l.RelayIdentityId)
                .Select(g => g.FirstOrDefault(l => l.Status == RelayBindingStatus.Active) ?? g.First())
                .ToList();
        }

        // Distinct RelayIdentityIds sharing an endpoint mean the same host:port was
        // registered under two signing keys (relay re-key / impersonation). Both tiles
        // must stay visible so the user can remove the stale one — log for diagnosis.
        foreach (var endpointGroup in links.GroupBy(l => l.Endpoint).Where(g => g.Count() > 1))
        {
            _logger.LogWarning(
                "Endpoint {Endpoint} is registered under {Count} distinct RelayIdentityIds — possible relay re-key; both tiles shown",
                endpointGroup.Key, endpointGroup.Count());
        }

        // Commit phase: every ObservableList / [ObservableProperty] mutation runs on the
        // UI thread. Committing from a ThreadPool continuation posts collection-changed
        // notifications while the synchronized view has already been mutated, letting
        // bound controls double-apply queued deltas (duplicate rail tiles).
        await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                _activePersonaId = personaId;

                var pool = new List<RelayChannelModel>(links.Count);
                foreach (var link in links)
                {
                    var status = link.Status switch
                    {
                        RelayBindingStatus.Active => RelayConnectionStatus.Connected,
                        RelayBindingStatus.Inactive => RelayConnectionStatus.Disconnected,
                        _ => RelayConnectionStatus.Disconnected
                    };
    
                    pool.Add(new RelayChannelModel(
                        relayIdentityId: link.RelayIdentityId,
                        displayName: link.DisplayName,
                        endpoint: link.Endpoint,
                        status: status,
                        latencyMs: 0,
                        unreadCount: 0,
                        displayOrder: 0,
                        isLocalRelayHost: link.IsLocalRelayHost));
                }
    
                var unplaced = new Dictionary<PublicIdentityId, RelayChannelModel>(pool.Count);
                foreach (var model in pool)
                {
                    unplaced[model.RelayIdentityId] = model;
                }
    
                _railItems.Clear();
                if (layout?.Slots is { } slots)
                {
                    foreach (var slot in slots)
                    {
                        if (slot.Kind == RelayRailSlotKind.Folder && slot.FolderId is { } folderGuid)
                        {
                            var folder = new RelayFolderModel(
                                RelayFolderId.FromGuid(folderGuid),
                                string.IsNullOrWhiteSpace(slot.FolderName) ? DefaultFolderName : slot.FolderName!,
                                slot.IsExpanded);
                            if (slot.MemberRelayIds is { } memberIds)
                            {
                                foreach (var memberGuid in memberIds)
                                {
                                    var memberId = new PublicIdentityId(memberGuid);
                                    if (unplaced.Remove(memberId, out var member))
                                    {
                                        folder.Relays.Add(member);
                                    }
                                }
                            }
    
                            // Empty folders (every member unlinked) are auto-dissolved.
                            if (folder.Relays.Count > 0)
                            {
                                _railItems.Add(folder);
                            }
                        }
                        else if (slot.RelayId is { } relayGuid)
                        {
                            var relayId = new PublicIdentityId(relayGuid);
                            if (unplaced.Remove(relayId, out var model))
                            {
                                _railItems.Add(model);
                            }
                        }
                    }
                }
    
                // Newly linked relays with no persisted slot append at the end, in link order.
                foreach (var model in pool)
                {
                    if (unplaced.Remove(model.RelayIdentityId, out var placed))
                    {
                        _railItems.Add(placed);
                    }
                }
    
                RebuildFlatListLocked();
            }

            ReconcileLeftRailSelection();
            UpdateTotalUnread();
        }, ct).ConfigureAwait(false);

        await PersistLayoutAsync(personaId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps the Left Rail selection coherent with the loaded relay set: when nothing is
    /// selected the first relay becomes active, and a selection pointing at a relay that
    /// no longer exists is cleared ([NAV-01]).
    /// </summary>
    private void ReconcileLeftRailSelection()
    {
        PublicIdentityId? firstRelayId;
        bool selectionIsLiveRelay;
        lock (_lock)
        {
            firstRelayId = _relaysList.Count > 0 ? _relaysList[0].RelayIdentityId : null;
            selectionIsLiveRelay = _navigationService.ActiveLeftRailTarget.CurrentValue
                is LeftRailTarget.RelayTarget rt
                && _relaysList.Any(r => r.RelayIdentityId == rt.RelayIdentityId);
        }

        if (firstRelayId is null)
        {
            _navigationService.ClearLeftRailSelection();
        }
        else if (!selectionIsLiveRelay)
        {
            _navigationService.NavigateToRelay(firstRelayId.Value, expandSidebar: false);
        }
    }

    public void SetRelayUnreadCounts(IReadOnlyDictionary<PublicIdentityId, int> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);

        // Caller is ConversationStateService on any thread; INPC updates commit on the UI thread.
        OnUiThread.Post(() =>
        {
            lock (_lock)
            {
                foreach (var relay in _relaysList)
                {
                    relay.UnreadCount = counts.TryGetValue(relay.RelayIdentityId, out var count) ? count : 0;
                }
            }

            UpdateTotalUnread();
        });
    }

    public Task<RelayChannelModel> AddRelayAsync(
        PublicIdentityId personaId,
        string endpoint,
        string? friendlyName = null,
        CancellationToken ct = default)
    {
        return AddRelayAsync(personaId, RelayEndpoint.Parse(endpoint), friendlyName, ct);
    }

    public Task<RelayChannelModel> AddRelayAsync(
        PublicIdentityId personaId,
        RelayEndpoint endpoint,
        string? friendlyName = null,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => AddRelayCoreAsync(personaId, endpoint, friendlyName, t), ct);

    private async Task<RelayChannelModel> AddRelayCoreAsync(
        PublicIdentityId personaId,
        RelayEndpoint endpoint,
        string? friendlyName,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!personaId.IsValid) throw new ArgumentException("Invalid persona ID", nameof(personaId));

        _logger.LogInformation("Adding relay {Endpoint} for persona {PersonaId}", endpoint, personaId);

        RelayChannelModel? existingModel = null;
        lock (_lock)
        {
            existingModel = _relaysList.FirstOrDefault(r => r.Endpoint.Equals(endpoint));
        }

        if (existingModel != null)
        {
            _logger.LogInformation("Relay {Endpoint} is already present in state for persona {PersonaId}", endpoint, personaId);
            return existingModel;
        }

        // Ensure relay is registered in directory
        var existingEntries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var entry = existingEntries.FirstOrDefault(e => e.Endpoint.Equals(endpoint));
        PublicIdentityId relayIdentityId;

        if (entry != null)
        {
            relayIdentityId = entry.RelayIdentityId;
        }
        else
        {
            // TOFU: probe the relay for its Ed25519 signing key — the registered
            // RelayIdentityId is the canonical derivation. A relay that cannot prove
            // its identity is not registered (fail-closed; no generated ids).
            var probeResult = await _relayProvisioner.ProbeRelayIdentityAsync(endpoint, ct).ConfigureAwait(false);
            if (probeResult.IsFailure)
            {
                _logger.LogWarning("Relay identity probe failed for {Endpoint}: {Error}", endpoint, probeResult.Error!.Description);
                throw new InvalidOperationException($"Relay did not prove its identity: {probeResult.Error!.Description}");
            }

            var probedRelayKey = probeResult.Value!;
            relayIdentityId = RelayRegistration.DeriveRelayIdentityId(probedRelayKey);

            var regResult = await _relayDirectory.RegisterRemoteRelayAsync(endpoint, probedRelayKey, ct: ct).ConfigureAwait(false);
            if (regResult.IsFailure)
            {
                _logger.LogWarning("RegisterRemoteRelayAsync failed for {Endpoint}: {Error}", endpoint, regResult.Error.Description);
                throw new InvalidOperationException(regResult.Error.Description);
            }
        }

        // Ensure identity is linked
        var linkResult = await _relayDirectory.LinkIdentityAsync(relayIdentityId, personaId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, ct: ct).ConfigureAwait(false);
        if (linkResult.IsFailure)
        {
            _logger.LogWarning("LinkIdentityAsync failed for relay {RelayId} and persona {PersonaId}: {Error}",
                relayIdentityId, personaId, linkResult.Error.Description);
        }

        var displayName = !string.IsNullOrWhiteSpace(friendlyName)
            ? friendlyName
            : (entry != null && !string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.DisplayName : endpoint.ToString());

        // Commit phase: rail append + flat-list rebuild run on the UI thread.
        var model = await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var created = new RelayChannelModel(
                    relayIdentityId: relayIdentityId,
                    displayName: displayName,
                    endpoint: endpoint,
                    status: RelayConnectionStatus.Connected,
                    latencyMs: 0,
                    unreadCount: 0,
                    displayOrder: _relaysList.Count,
                    isLocalRelayHost: entry?.IsLocalRelayHost ?? false);

                _railItems.Add(created);
                RebuildFlatListLocked();
                return created;
            }
        }, ct).ConfigureAwait(false);

        await PersistLayoutAsync(personaId, ct).ConfigureAwait(false);
        await OnUiThread.RunAsync(UpdateTotalUnread, ct).ConfigureAwait(false);
        return model;
    }

    public async Task RemoveRelayAsync(PublicIdentityId personaId, PublicIdentityId relayId, CancellationToken ct = default)
    {
        if (!personaId.IsValid || !relayId.IsValid) return;

        _logger.LogInformation("Removing relay {RelayId} for persona {PersonaId}", relayId, personaId);

        try
        {
            await OffUiThread.RunAsync(
                t => _relayDirectory.UnlinkIdentityAsync(relayId, personaId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, t), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to unlink relay {RelayId} from directory", relayId);
        }

        await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                RemoveRelayFromRailLocked(relayId);
            }

            UpdateTotalUnread();
        }, ct).ConfigureAwait(false);

        await PersistLayoutAsync(personaId, ct).ConfigureAwait(false);
    }

    public async Task ReorderRailSlotsAsync(PublicIdentityId personaId, int fromIndex, int toIndex, CancellationToken ct = default)
    {
        var moved = await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                if (fromIndex < 0 || fromIndex >= _railItems.Count
                    || toIndex < 0 || toIndex >= _railItems.Count
                    || fromIndex == toIndex)
                {
                    return false;
                }

                _railItems.Move(fromIndex, toIndex);
                RebuildFlatListLocked();
                return true;
            }
        }, ct).ConfigureAwait(false);

        if (moved)
        {
            await PersistLayoutAsync(personaId, ct).ConfigureAwait(false);
        }
    }

    public async Task<RelayFolderId> GroupRelaysIntoFolderAsync(
        PublicIdentityId personaId,
        PublicIdentityId targetRelayId,
        PublicIdentityId droppedRelayId,
        string defaultName = DefaultFolderName,
        CancellationToken ct = default)
    {
        var folderId = await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var target = FindRootSlot(targetRelayId) as RelayChannelModel;
                var dropped = FindRootSlot(droppedRelayId) as RelayChannelModel;
                if (target is null || dropped is null || ReferenceEquals(target, dropped))
                {
                    return (RelayFolderId?)null;
                }

                _railItems.Remove(dropped);
                var insertAt = _railItems.IndexOf(target);
                _railItems.RemoveAt(insertAt);

                var folder = new RelayFolderModel(RelayFolderId.New(), defaultName, isExpanded: true);
                folder.Relays.Add(target);
                folder.Relays.Add(dropped);
                _railItems.Insert(insertAt, folder);
                RebuildFlatListLocked();
                return folder.FolderId;
            }
        }, ct).ConfigureAwait(false);

        if (folderId is null)
        {
            return default;
        }

        await PersistLayoutAsync(personaId, ct).ConfigureAwait(false);
        return folderId.Value;
    }

    public async Task MoveRelayIntoFolderAsync(
        PublicIdentityId personaId,
        PublicIdentityId relayId,
        RelayFolderId folderId,
        int? insertIndex = null,
        CancellationToken ct = default)
    {
        var moved = await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var folder = _railItems.OfType<RelayFolderModel>().FirstOrDefault(f => f.FolderId == folderId);
                var item = FindRailItem(relayId) as RelayChannelModel;
                if (folder is null || item is null)
                {
                    return false;
                }

                var sourceFolder = _railItems.OfType<RelayFolderModel>().FirstOrDefault(f => f.Relays.Contains(item));
                if (ReferenceEquals(sourceFolder, folder))
                {
                    // Reorder within the same folder.
                    var from = folder.Relays.IndexOf(item);
                    var to = Math.Clamp(insertIndex ?? folder.Relays.Count - 1, 0, folder.Relays.Count - 1);
                    if (from >= 0 && from != to)
                    {
                        folder.Relays.Move(from, to);
                    }
                }
                else
                {
                    RemoveRelayFromRailLocked(relayId);
                    var insertAt = Math.Clamp(insertIndex ?? folder.Relays.Count, 0, folder.Relays.Count);
                    folder.Relays.Insert(insertAt, item);
                }

                RebuildFlatListLocked();
                return true;
            }
        }, ct).ConfigureAwait(false);

        if (moved)
        {
            await PersistLayoutAsync(personaId, ct).ConfigureAwait(false);
        }
    }

    public async Task ExtractRelayFromFolderAsync(PublicIdentityId personaId, PublicIdentityId relayId, int targetRootIndex, CancellationToken ct = default)
    {
        var moved = await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var folder = _railItems.OfType<RelayFolderModel>().FirstOrDefault(f => f.Relays.Any(m => m.RelayIdentityId == relayId));
                var member = folder?.Relays.FirstOrDefault(m => m.RelayIdentityId == relayId);
                if (folder is null || member is null)
                {
                    return false;
                }

                folder.Relays.Remove(member);
                if (folder.Relays.Count == 0)
                {
                    _railItems.Remove(folder);
                }

                var insertAt = Math.Clamp(targetRootIndex, 0, _railItems.Count);
                _railItems.Insert(insertAt, member);
                RebuildFlatListLocked();
                return true;
            }
        }, ct).ConfigureAwait(false);

        if (moved)
        {
            await PersistLayoutAsync(personaId, ct).ConfigureAwait(false);
        }
    }

    public async Task RenameFolderAsync(PublicIdentityId personaId, RelayFolderId folderId, string newName, CancellationToken ct = default)
    {
        var renamed = await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var folder = _railItems.OfType<RelayFolderModel>().FirstOrDefault(f => f.FolderId == folderId);
                if (folder is null || string.IsNullOrWhiteSpace(newName))
                {
                    return false;
                }

                folder.Name = newName;
                folder.EditName = newName;
                folder.IsRenaming = false;
                return true;
            }
        }, ct).ConfigureAwait(false);

        if (renamed)
        {
            await PersistLayoutAsync(personaId, ct).ConfigureAwait(false);
        }
    }

    public async Task UngroupFolderAsync(PublicIdentityId personaId, RelayFolderId folderId, CancellationToken ct = default)
    {
        var ungrouped = await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var folder = _railItems.OfType<RelayFolderModel>().FirstOrDefault(f => f.FolderId == folderId);
                if (folder is null)
                {
                    return false;
                }

                var index = _railItems.IndexOf(folder);
                _railItems.RemoveAt(index);
                foreach (var member in folder.Relays)
                {
                    _railItems.Insert(index++, member);
                }
                RebuildFlatListLocked();
                return true;
            }
        }, ct).ConfigureAwait(false);

        if (ungrouped)
        {
            await PersistLayoutAsync(personaId, ct).ConfigureAwait(false);
        }
    }

    public async Task SetFolderExpandedAsync(PublicIdentityId personaId, RelayFolderId folderId, bool isExpanded, CancellationToken ct = default)
    {
        var changed = await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var folder = _railItems.OfType<RelayFolderModel>().FirstOrDefault(f => f.FolderId == folderId);
                if (folder is null || folder.IsExpanded == isExpanded)
                {
                    return false;
                }

                folder.IsExpanded = isExpanded;
                return true;
            }
        }, ct).ConfigureAwait(false);

        if (changed)
        {
            await PersistLayoutAsync(personaId, ct).ConfigureAwait(false);
        }
    }

    public void UpdateRelayStatus(PublicIdentityId relayId, RelayConnectionStatus status, int latencyMs)
    {
        // Caller is an event subscriber; INPC updates commit on the UI thread.
        OnUiThread.Post(() =>
        {
            lock (_lock)
            {
                var model = _relaysList.FirstOrDefault(r => r.RelayIdentityId == relayId);
                if (model != null)
                {
                    model.Status = status;
                    model.LatencyMs = latencyMs;
                }
            }
        });
    }

    /// <summary>Removes a relay from wherever it sits in the rail — root slot or folder member — dissolving an emptied folder. Caller holds <see cref="_lock"/>.</summary>
    private void RemoveRelayFromRailLocked(PublicIdentityId relayId)
    {
        for (var i = _railItems.Count - 1; i >= 0; i--)
        {
            switch (_railItems[i])
            {
                case RelayChannelModel relay when relay.RelayIdentityId == relayId:
                    _railItems.RemoveAt(i);
                    RebuildFlatListLocked();
                    return;
                case RelayFolderModel folder:
                {
                    var member = folder.Relays.FirstOrDefault(m => m.RelayIdentityId == relayId);
                    if (member is not null)
                    {
                        folder.Relays.Remove(member);
                        if (folder.Relays.Count == 0)
                        {
                            _railItems.RemoveAt(i);
                        }
                        RebuildFlatListLocked();
                        return;
                    }
                    break;
                }
            }
        }
    }

    private RelayRailItemModel? FindRootSlot(PublicIdentityId relayId) =>
        _railItems.FirstOrDefault(i => i is RelayChannelModel r && r.RelayIdentityId == relayId);

    private RelayRailItemModel? FindRailItem(PublicIdentityId relayId)
    {
        foreach (var item in _railItems)
        {
            switch (item)
            {
                case RelayChannelModel relay when relay.RelayIdentityId == relayId:
                    return relay;
                case RelayFolderModel folder:
                    var member = folder.Relays.FirstOrDefault(m => m.RelayIdentityId == relayId);
                    if (member is not null)
                    {
                        return member;
                    }
                    break;
            }
        }
        return null;
    }

    /// <summary>Rebuilds the flat lookup list in rail display order. Caller holds <see cref="_lock"/>.</summary>
    private void RebuildFlatListLocked()
    {
        _relaysList.Clear();
        var order = 0;
        foreach (var item in _railItems)
        {
            switch (item)
            {
                case RelayChannelModel relay:
                    relay.DisplayOrder = order++;
                    _relaysList.Add(relay);
                    break;
                case RelayFolderModel folder:
                    foreach (var member in folder.Relays)
                    {
                        member.DisplayOrder = order++;
                        _relaysList.Add(member);
                    }
                    break;
            }
        }
    }

    private PersonaRelayLayoutDto ToLayoutDto()
    {
        var slots = new List<RelayRailSlotDto>(_railItems.Count);
        foreach (var item in _railItems)
        {
            switch (item)
            {
                case RelayChannelModel relay:
                    slots.Add(new RelayRailSlotDto(RelayRailSlotKind.Relay, relay.RelayIdentityId.Value, null, null, false, null));
                    break;
                case RelayFolderModel folder:
                    slots.Add(new RelayRailSlotDto(
                        RelayRailSlotKind.Folder,
                        null,
                        folder.FolderId.Value,
                        folder.Name,
                        folder.IsExpanded,
                        folder.Relays.Select(m => m.RelayIdentityId.Value).ToList()));
                    break;
            }
        }
        return new PersonaRelayLayoutDto(slots);
    }

    private async Task<PersonaRelayLayoutDto?> LoadLayoutAsync(PublicIdentityId personaId, CancellationToken ct)
    {
        try
        {
            var json = await _settings.GetAppSettingAsync(SidebarLayoutKeys.Relays(personaId), ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }
            return JsonSerializer.Deserialize<PersonaRelayLayoutDto>(json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read persisted rail layout for persona {PersonaId}; rebuilding flat", personaId);
            return null;
        }
    }

    private async Task PersistLayoutAsync(PublicIdentityId personaId, CancellationToken ct)
    {
        PersonaRelayLayoutDto layout;
        lock (_lock)
        {
            layout = ToLayoutDto();
        }

        try
        {
            await _settings.SetAppSettingAsync(
                SidebarLayoutKeys.Relays(personaId),
                JsonSerializer.Serialize(layout),
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist rail layout for persona {PersonaId}", personaId);
        }
    }

    private void UpdateTotalUnread()
    {
        int total = 0;
        lock (_lock)
        {
            foreach (var relay in _relaysList)
            {
                total += relay.UnreadCount;
            }
        }

        _totalRelayUnreadCount.Value = total;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _bag.Dispose();
        _relaysView.Dispose();
        _railItemsView.Dispose();
        _totalRelayUnreadCount.Dispose();
    }
}
