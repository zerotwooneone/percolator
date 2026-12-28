// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Application.Connections;
using Percolator.Application.Ports;
using Percolator.Application.Profiles.Events;
using Percolator.Desktop.Common;
using Percolator.Desktop.Common.Collections;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.PluginSdk.Events;
using R3;

/// <summary>
/// UI state service managing the quarantined inbound contact requests queue and
/// driving the Left Rail indicator light ([UISS-001], [UISS-002],
/// [DEC-PULL-BASED-CONSENT-STAGING]). Queries run off the UI thread; all
/// ObservableList/[ObservableProperty] commits run on the UI thread [UISS-002].
/// </summary>
public sealed class InboundRequestStateService : IInboundRequestStateService
{
    private static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(50);

    private readonly IPeerContactQueryService _contactQueryService;
    private readonly IInboundConnectionWorkflow _inboundWorkflow;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IPersonaAvatarCache _avatarCache;
    private readonly IGroupInvitationQueryService _groupInvitationQuery;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<InboundRequestStateService> _logger;
    private readonly TimeProvider _timeProvider;

    private readonly ObservableList<InboundPendingRequestModel> _requestsList = new();
    private readonly ISynchronizedView<InboundPendingRequestModel, InboundPendingRequestModel> _requestsView;
    private readonly ObservableList<PendingGroupInviteModel> _groupInvitesList = new();
    private readonly ISynchronizedView<PendingGroupInviteModel, PendingGroupInviteModel> _groupInvitesView;
    private readonly ReactiveProperty<int> _pendingCount = new(0);
    private int _requestCount;
    private int _groupInviteCount;
    private readonly Subject<PublicIdentityId> _reloadRequests = new();
    private readonly object _lock = new();
    private readonly object _triggerLock = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private CancellationTokenSource _personaCts = new();
    private long _loadGeneration;
    private DisposableBag _bag;
    private PublicIdentityId? _activePersonaId;
    private volatile bool _disposed;

    public InboundRequestStateService(
        IPeerContactQueryService contactQueryService,
        IInboundConnectionWorkflow inboundWorkflow,
        ICurrentPersonaService currentPersonaService,
        IPersonaAvatarCache avatarCache,
        IGroupInvitationQueryService groupInvitationQuery,
        IRelayDirectory relayDirectory,
        IServiceScopeFactory scopeFactory,
        IEventSubscriber eventSubscriber,
        ILogger<InboundRequestStateService> logger,
        TimeProvider timeProvider)
    {
        _contactQueryService = contactQueryService ?? throw new ArgumentNullException(nameof(contactQueryService));
        _inboundWorkflow = inboundWorkflow ?? throw new ArgumentNullException(nameof(inboundWorkflow));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _avatarCache = avatarCache ?? throw new ArgumentNullException(nameof(avatarCache));
        _groupInvitationQuery = groupInvitationQuery ?? throw new ArgumentNullException(nameof(groupInvitationQuery));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        ArgumentNullException.ThrowIfNull(eventSubscriber);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        _requestsView = _requestsList.CreateView(x => x);
        _groupInvitesView = _groupInvitesList.CreateView(x => x);

        _requestsView.ObserveCountChanged(notifyCurrentCount: true)
            .Subscribe(count =>
            {
                _requestCount = count;
                _pendingCount.Value = _requestCount + _groupInviteCount;
            })
            .AddTo(ref _bag);

        _groupInvitesView.ObserveCountChanged(notifyCurrentCount: true)
            .Subscribe(count =>
            {
                _groupInviteCount = count;
                _pendingCount.Value = _requestCount + _groupInviteCount;
            })
            .AddTo(ref _bag);

        _reloadRequests
            .ThrottleFirstLast(CoalesceWindow, _timeProvider)
            .SubscribeAwait(async (personaId, ct) =>
            {
                await LoadRequestsInternalAsync(personaId, requireAlreadyActive: true, ct).ConfigureAwait(false);
            }, AwaitOperation.Switch)
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<InboundContactRequestReceivedEvent>()
            .Subscribe(evt =>
            {
                PublicIdentityId? activePersona;
                lock (_lock)
                {
                    if (_disposed) return;
                    activePersona = _activePersonaId;
                }

                if (activePersona.HasValue && evt.OwnerIdentityId == activePersona.Value)
                {
                    TriggerReload(activePersona.Value);
                }
            })
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<ContactRequestApprovedEvent>()
            .Subscribe(evt => HandleRequestRemovedEvent(evt.OwnerIdentityId, evt.RemotePeerId))
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<ContactRequestRejectedEvent>()
            .Subscribe(evt => HandleRequestRemovedEvent(evt.OwnerIdentityId, evt.RemotePeerId))
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<GroupInvitationReceivedApplicationEvent>()
            .Subscribe(evt =>
            {
                PublicIdentityId? activePersona;
                lock (_lock)
                {
                    if (_disposed) return;
                    activePersona = _activePersonaId;
                }

                if (activePersona.HasValue && evt.RecipientIdentityId == activePersona.Value)
                {
                    TriggerReload(activePersona.Value);
                }
            })
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<GroupRosterSynchronizedApplicationEvent>()
            .Subscribe(evt =>
            {
                PublicIdentityId? activePersona;
                lock (_lock)
                {
                    if (_disposed) return;
                    activePersona = _activePersonaId;
                }

                if (activePersona.HasValue && evt.LocalOwnerId == activePersona.Value)
                {
                    TriggerReload(activePersona.Value);
                }
            })
            .AddTo(ref _bag);

        if (_currentPersonaService.CurrentPersona is { } initialPersona && initialPersona.IdentityId.IsValid)
        {
            _ = LoadRequestsInternalAsync(initialPersona.IdentityId, requireAlreadyActive: false, _disposeCts.Token);
        }

        _currentPersonaService.CurrentPersonaChanged
            .SubscribeAwait(async (persona, ct) =>
            {
                if (persona != null && persona.IdentityId.IsValid)
                {
                    await LoadRequestsInternalAsync(persona.IdentityId, requireAlreadyActive: false, ct).ConfigureAwait(false);
                }
                else
                {
                    CancelAndClearActivePersona();
                }
            }, AwaitOperation.Switch)
            .AddTo(ref _bag);
    }

    public ReadOnlyReactiveProperty<int> PendingCount => _pendingCount;

    public ISynchronizedView<InboundPendingRequestModel, InboundPendingRequestModel> Requests => _requestsView;

    public ISynchronizedView<PendingGroupInviteModel, PendingGroupInviteModel> GroupInvites => _groupInvitesView;

    public Task LoadRequestsForPersonaAsync(PublicIdentityId personaId, CancellationToken ct = default)
        => LoadRequestsInternalAsync(personaId, requireAlreadyActive: false, ct);

    private async Task LoadRequestsInternalAsync(
        PublicIdentityId personaId,
        bool requireAlreadyActive,
        CancellationToken ct)
    {
        if (_disposed || !personaId.IsValid) return;

        CancellationTokenSource? oldCts = null;
        CancellationTokenSource linkedCts;
        long generation;
        var clearForPersonaSwitch = false;

        lock (_lock)
        {
            if (_disposed) return;

            if (requireAlreadyActive && (!_activePersonaId.HasValue || _activePersonaId.Value != personaId))
            {
                return;
            }

            if (_activePersonaId.HasValue && _activePersonaId.Value != personaId)
            {
                clearForPersonaSwitch = true;
                oldCts = _personaCts;
                _personaCts = new CancellationTokenSource();
            }

            _activePersonaId = personaId;
            generation = ++_loadGeneration;
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token, _personaCts.Token);
        }

        // ObservableList commits run on the UI thread — the caller may be an event-bus
        // thread with no UI context to resume on.
        if (clearForPersonaSwitch)
        {
            await OnUiThread.RunAsync(() =>
            {
                lock (_lock)
                {
                    _requestsList.Clear();
                    _groupInvitesList.Clear();
                }
            }, linkedCts.Token).ConfigureAwait(false);
        }

        if (oldCts != null)
        {
            oldCts.Cancel();
            oldCts.Dispose();
        }

        using (linkedCts)
        {
            if (linkedCts.IsCancellationRequested) return;

            _logger.LogInformation("Loading quarantined inbound requests for persona {PersonaId}", personaId);

            try
            {
                var (pending, avatars, pendingInvites, relayEntries, inviterProfiles, inviterAvatars) =
                    await OffUiThread.RunAsync(t => FetchInboundRequestsAsync(personaId, t), linkedCts.Token)
                        .ConfigureAwait(false);

                // Commit phase: SyncInPlace writes run on the UI thread so notifications
                // stay in lockstep with the mutation.
                await OnUiThread.RunAsync(() =>
                {
                    lock (_lock)
                    {
                        if (_disposed || linkedCts.IsCancellationRequested || _loadGeneration != generation || _activePersonaId != personaId)
                        {
                            return;
                        }

                        var desiredRequests = new List<InboundPendingRequestModel>(pending.Count);
                        foreach (var item in pending)
                        {
                            var hex = item.IdentityId.Value.ToString("N");
                            var preview = hex.Length >= 8 ? $"{hex[..4]}...{hex[^4..]}" : hex;
                            desiredRequests.Add(new InboundPendingRequestModel(
                                item.IdentityId,
                                string.IsNullOrWhiteSpace(item.DisplayName) ? $"Peer {preview}" : item.DisplayName,
                                preview,
                                item.AddedAtUtc,
                                avatars.GetValueOrDefault(item.IdentityId)));
                        }
                        ObservableListDiff.SyncInPlace(_requestsList, desiredRequests, m => m.RequesterId);
    
                        var desiredInvites = new List<PendingGroupInviteModel>(pendingInvites.Count);
                        foreach (var invite in pendingInvites)
                        {
                            var inviterHex = invite.InviterId.Value.ToString("N");
                            var inviterPreview = inviterHex.Length >= 8 ? $"{inviterHex[..4]}...{inviterHex[^4..]}" : inviterHex;
                            var relayEntry = string.IsNullOrWhiteSpace(invite.RelayEndpoint)
                                ? null
                                : relayEntries.FirstOrDefault(r => string.Equals(
                                    r.Endpoint.Value, invite.RelayEndpoint, StringComparison.OrdinalIgnoreCase));
    
                            inviterProfiles.TryGetValue(invite.InviterId, out var profile);
                            desiredInvites.Add(new PendingGroupInviteModel(
                                invite.InvitationId,
                                invite.TargetGroupChannelId,
                                invite.GroupName,
                                invite.InviterId,
                                string.IsNullOrWhiteSpace(profile?.DisplayName) ? $"Peer {inviterPreview}" : profile!.DisplayName,
                                inviterAvatars.GetValueOrDefault(invite.InviterId),
                                invite.RelayEndpoint,
                                relayEntry?.RelayIdentityId,
                                DateTimeOffset.FromUnixTimeMilliseconds((long)invite.ExpiresAtUnixMs)));
                        }
                        ObservableListDiff.SyncInPlace(_groupInvitesList, desiredInvites, m => m.InvitationId);
                    }
                }, linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected when superseded by AwaitOperation.Switch, persona switch, or disposal
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load inbound requests for persona {PersonaId}", personaId);
            }
        }
    }

    /// <summary>
    /// Vault-bound fetch phase of <see cref="LoadRequestsInternalAsync"/>: contact query,
    /// pending group invites, relay directory, and inviter profiles/avatars — all off the
    /// UI thread. List mutation stays on the caller's continuation under <c>_lock</c>.
    /// </summary>
    private async Task<(List<PeerContactSummaryReadModel> Pending,
                        Dictionary<PublicIdentityId, byte[]?> Avatars,
                        IReadOnlyList<GroupInvitationSummaryReadModel> PendingInvites,
                        IReadOnlyList<RelayDirectoryEntry> RelayEntries,
                        IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel> InviterProfiles,
                        Dictionary<PublicIdentityId, byte[]?> InviterAvatars)> FetchInboundRequestsAsync(
        PublicIdentityId personaId,
        CancellationToken ct)
    {
        var summaries = await _contactQueryService.GetContactSummariesAsync(personaId, ct).ConfigureAwait(false);
        var pending = summaries.Where(c => c.State == ContactState.PendingApproval).ToList();

        var avatars = new Dictionary<PublicIdentityId, byte[]?>();
        foreach (var item in pending)
        {
            avatars[item.IdentityId] = await _avatarCache.GetPeerAvatarAsync(personaId, item.IdentityId, ct).ConfigureAwait(false);
        }

        var pendingInvites = await _groupInvitationQuery
            .GetPendingInvitationsAsync(personaId, ct)
            .ConfigureAwait(false);

        var relayEntries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);

        IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel> inviterProfiles;
        using (var profileScope = _scopeFactory.CreateScope())
        {
            var profileQuery = profileScope.ServiceProvider.GetRequiredService<IPeerProfileQueryService>();
            inviterProfiles = await profileQuery.GetProfilesAsync(
                    personaId,
                    pendingInvites.Select(i => i.InviterId).Distinct(),
                    ct)
                .ConfigureAwait(false);
        }

        var inviterAvatars = new Dictionary<PublicIdentityId, byte[]?>();
        foreach (var inviterId in pendingInvites.Select(i => i.InviterId).Distinct())
        {
            if (!avatars.TryGetValue(inviterId, out var cached))
            {
                cached = await _avatarCache.GetPeerAvatarAsync(personaId, inviterId, ct).ConfigureAwait(false);
            }
            inviterAvatars[inviterId] = cached;
        }

        return (pending, avatars, pendingInvites, relayEntries, inviterProfiles, inviterAvatars);
    }

    private void HandleRequestRemovedEvent(PublicIdentityId ownerIdentityId, PublicIdentityId remotePeerId)
    {
        OnUiThread.Post(() =>
        {
            PublicIdentityId? reloadPersonaId = null;

            lock (_lock)
            {
                if (_disposed || !_activePersonaId.HasValue || ownerIdentityId != _activePersonaId.Value)
                {
                    return;
                }

                var existing = _requestsList.FirstOrDefault(r => r.RequesterId == remotePeerId);
                if (existing != null)
                {
                    _requestsList.Remove(existing);
                }
                else
                {
                    reloadPersonaId = _activePersonaId.Value;
                }
            }

            if (reloadPersonaId.HasValue)
            {
                TriggerReload(reloadPersonaId.Value);
            }
        });
    }

    private void TriggerReload(PublicIdentityId personaId)
    {
        lock (_triggerLock)
        {
            if (_disposed) return;
            _reloadRequests.OnNext(personaId);
        }
    }

    private void CancelAndClearActivePersona()
    {
        CancellationTokenSource oldCts;
        lock (_lock)
        {
            if (_disposed) return;
            _activePersonaId = null;
            _loadGeneration++;
            oldCts = _personaCts;
            _personaCts = new CancellationTokenSource();
        }

        OnUiThread.Post(() =>
        {
            lock (_lock)
            {
                _requestsList.Clear();
                _groupInvitesList.Clear();
            }
        });

        oldCts.Cancel();
        oldCts.Dispose();
    }

    public async Task AcceptRequestAsync(PublicIdentityId personaId, PublicIdentityId requesterId, CancellationToken ct = default)
    {
        if (_disposed || !personaId.IsValid || !requesterId.IsValid) return;

        _logger.LogInformation("Accepting inbound request from {RequesterId} for persona {PersonaId}", requesterId, personaId);

        var result = await OffUiThread.RunAsync(
            t => _inboundWorkflow.AcceptRequestAsync(personaId, requesterId, t), ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            _logger.LogWarning("Failed to accept inbound request from {RequesterId}: {Error}", requesterId, result.Error.Description);
            return;
        }

        await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var existing = _requestsList.FirstOrDefault(r => r.RequesterId == requesterId);
                if (existing != null)
                {
                    _requestsList.Remove(existing);
                }
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task RejectRequestAsync(PublicIdentityId personaId, PublicIdentityId requesterId, CancellationToken ct = default)
    {
        if (_disposed || !personaId.IsValid || !requesterId.IsValid) return;

        _logger.LogInformation("Rejecting inbound request from {RequesterId} for persona {PersonaId}", requesterId, personaId);

        var result = await OffUiThread.RunAsync(
            t => _inboundWorkflow.RejectRequestAsync(personaId, requesterId, t), ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            _logger.LogWarning("Failed to reject inbound request from {RequesterId}: {Error}", requesterId, result.Error.Description);
            return;
        }

        await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var existing = _requestsList.FirstOrDefault(r => r.RequesterId == requesterId);
                if (existing != null)
                {
                    _requestsList.Remove(existing);
                }
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task BlockRequestAsync(PublicIdentityId personaId, PublicIdentityId requesterId, CancellationToken ct = default)
    {
        if (_disposed || !personaId.IsValid || !requesterId.IsValid) return;

        _logger.LogInformation("Blocking requester {RequesterId} per SYS-BLOCK-WIRE-INDISTINGUISHABILITY", requesterId);

        var result = await OffUiThread.RunAsync(
            t => _inboundWorkflow.BlockRequestAsync(personaId, requesterId, t), ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            _logger.LogWarning("Failed to block inbound requester {RequesterId}: {Error}", requesterId, result.Error.Description);
            return;
        }

        await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var existing = _requestsList.FirstOrDefault(r => r.RequesterId == requesterId);
                if (existing != null)
                {
                    _requestsList.Remove(existing);
                }
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult<ChannelId>> AcceptGroupInviteAsync(
        PublicIdentityId personaId,
        InvitationId invitationId,
        CancellationToken ct = default)
    {
        if (_disposed || !personaId.IsValid)
        {
            return DomainResult<ChannelId>.Failure(new DomainError("PERSONA_INVALID", "Persona is not valid."));
        }

        PendingGroupInviteModel? invite;
        lock (_lock)
        {
            invite = _groupInvitesList.FirstOrDefault(i => i.InvitationId == invitationId);
        }

        if (invite == null)
        {
            return DomainResult<ChannelId>.Failure(new DomainError("INVITE_NOT_FOUND", "Invitation is not pending for this persona."));
        }

        _logger.LogInformation("Accepting group invitation {InvitationId} for persona {PersonaId}", invitationId, personaId);

        DomainResult result;
        using (var scope = _scopeFactory.CreateScope())
        {
            var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
            result = await OffUiThread.RunAsync(
                t => lifecycle.AcceptGroupInvitationAsync(
                    new AcceptGroupInvitationCommand(invitationId, personaId), t).AsTask(), ct).ConfigureAwait(false);
        }

        if (!result.IsSuccess)
        {
            _logger.LogWarning("Failed to accept group invitation {InvitationId}: {Error}", invitationId, result.Error.Description);
            return DomainResult<ChannelId>.Failure(result.Error);
        }

        await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var existing = _groupInvitesList.FirstOrDefault(i => i.InvitationId == invitationId);
                if (existing != null)
                {
                    _groupInvitesList.Remove(existing);
                }
            }
        }, ct).ConfigureAwait(false);

        return DomainResult<ChannelId>.Success(invite.TargetGroupChannelId);
    }

    public async Task<DomainResult> DeclineGroupInviteAsync(
        PublicIdentityId personaId,
        InvitationId invitationId,
        CancellationToken ct = default)
    {
        if (_disposed || !personaId.IsValid)
        {
            return DomainResult.Failure(new DomainError("PERSONA_INVALID", "Persona is not valid."));
        }

        _logger.LogInformation("Declining group invitation {InvitationId} for persona {PersonaId}", invitationId, personaId);

        DomainResult result;
        using (var scope = _scopeFactory.CreateScope())
        {
            var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
            result = await OffUiThread.RunAsync(
                t => lifecycle.DeclineGroupInvitationAsync(
                    new DeclineGroupInvitationCommand(invitationId, personaId), t).AsTask(), ct).ConfigureAwait(false);
        }

        if (!result.IsSuccess)
        {
            _logger.LogWarning("Failed to decline group invitation {InvitationId}: {Error}", invitationId, result.Error.Description);
            return result;
        }

        await OnUiThread.RunAsync(() =>
        {
            lock (_lock)
            {
                var existing = _groupInvitesList.FirstOrDefault(i => i.InvitationId == invitationId);
                if (existing != null)
                {
                    _groupInvitesList.Remove(existing);
                }
            }
        }, ct).ConfigureAwait(false);

        return result;
    }

    public void Dispose()
    {
        CancellationTokenSource personaCtsToDispose;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _activePersonaId = null;
            _loadGeneration++;
            personaCtsToDispose = _personaCts;
        }

        _disposeCts.Cancel();
        personaCtsToDispose.Cancel();

        _bag.Dispose();

        lock (_triggerLock)
        {
            _reloadRequests.OnCompleted();
            _reloadRequests.Dispose();
        }

        _requestsView.Dispose();
        _groupInvitesView.Dispose();
        _pendingCount.Dispose();

        personaCtsToDispose.Dispose();
        _disposeCts.Dispose();
    }
}
