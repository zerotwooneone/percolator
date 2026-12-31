// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Application.Channels.Events;
using Percolator.Application.Connections.Events;
using Percolator.Application.Ports;
using Percolator.Application.Profiles.Events;
using Percolator.Desktop.Common;
using Percolator.Desktop.Common.Collections;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;
using R3;

/// <summary>
/// Presentation state service managing active persona conversations, direct
/// peer-to-peer chats, relayed conversations, and staged outbound pending connections
/// ([UISS-001], [UISS-005]). Queries run off the UI thread; all ObservableList/
/// [ObservableProperty] commits run on the UI thread [UISS-002].
/// </summary>
public sealed class ConversationStateService : IConversationStateService
{
    private static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(50);

    private readonly IConversationListQueryService _conversationQueryService;
    private readonly IRelayStateService _relayStateService;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IPersonaAvatarCache _avatarCache;
    private readonly IGroupAvatarCache _groupAvatarCache;
    private readonly IConversationMuteStateService _muteState;
    private readonly ILogger<ConversationStateService> _logger;
    private readonly TimeProvider _timeProvider;

    private readonly ObservableList<ConversationSummaryModel> _conversationsList = new();
    private readonly ISynchronizedView<ConversationSummaryModel, ConversationSummaryModel> _conversationsView;
    private readonly Subject<PublicIdentityId> _reloadRequests = new();
    private readonly object _lock = new();
    private readonly object _triggerLock = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private CancellationTokenSource _personaCts = new();
    private long _loadGeneration;
    private DisposableBag _bag;
    private PublicIdentityId? _activePersonaId;
    private volatile bool _disposed;

    public ConversationStateService(
        IConversationListQueryService conversationQueryService,
        IRelayStateService relayStateService,
        ICurrentPersonaService currentPersonaService,
        IServiceScopeFactory scopeFactory,
        IPersonaAvatarCache avatarCache,
        IGroupAvatarCache groupAvatarCache,
        IConversationMuteStateService muteState,
        IEventSubscriber eventSubscriber,
        ILogger<ConversationStateService> logger,
        TimeProvider timeProvider)
    {
        _conversationQueryService = conversationQueryService ?? throw new ArgumentNullException(nameof(conversationQueryService));
        _relayStateService = relayStateService ?? throw new ArgumentNullException(nameof(relayStateService));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _avatarCache = avatarCache ?? throw new ArgumentNullException(nameof(avatarCache));
        _groupAvatarCache = groupAvatarCache ?? throw new ArgumentNullException(nameof(groupAvatarCache));
        _muteState = muteState ?? throw new ArgumentNullException(nameof(muteState));
        ArgumentNullException.ThrowIfNull(eventSubscriber);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        _conversationsView = _conversationsList.CreateView(x => x);

        // Mute changes made on any surface funnel through ConversationMuteChanged;
        // flip the canonical model flag under the UI-thread lock ([UISS-002]) — the
        // observable fires off the SetMuteAsync call path, which is not UI-affine.
        muteState.ConversationMuteChanged
            .Subscribe(evt => OnUiThread.Post(() =>
            {
                lock (_lock)
                {
                    if (_disposed || evt.OwnerId != _activePersonaId)
                    {
                        return;
                    }

                    var match = _conversationsList.FirstOrDefault(c => c.ConversationId == evt.ChannelId);
                    if (match != null)
                    {
                        match.IsMuted = evt.State.IsMutedAt(_timeProvider.GetUtcNow());
                    }
                }
            }))
            .AddTo(ref _bag);

        _reloadRequests
            .ThrottleFirstLast(CoalesceWindow, _timeProvider)
            .SubscribeAwait(async (personaId, ct) =>
            {
                await LoadConversationsInternalAsync(personaId, requireAlreadyActive: true, ct).ConfigureAwait(false);
            }, AwaitOperation.Switch)
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<DirectChannelCreatedEvent>()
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

        eventSubscriber.ObserveEvent<DirectChannelActivatedEvent>()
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
                    OnUiThread.Post(() =>
                    {
                        lock (_lock)
                        {
                            var match = _conversationsList.FirstOrDefault(c => c.PeerOrGroupId == evt.RemotePeerId && c.IsPendingOutbound);
                            if (match != null)
                            {
                                _logger.LogInformation("Transitioning pending conversation for peer {PeerId} to Connected on DirectChannelActivatedEvent", evt.RemotePeerId);
                                match.IsPendingOutbound = false;
                                match.DeliveryStatus = ConversationDeliveryStatus.Connected;
                                match.LastMessageSnippet = "Connected.";
                            }
                        }
                    });

                    TriggerReload(activePersona.Value);
                }
            })
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<PeerProfileUpdatedApplicationEvent>()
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

        eventSubscriber.ObserveEvent<ContactOutboundAcceptedEvent>()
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

        eventSubscriber.ObserveEvent<GroupMemberRemovedApplicationEvent>()
            .Subscribe(evt =>
            {
                lock (_lock)
                {
                    if (_disposed || !_activePersonaId.HasValue) return;

                    // The event carries the removed member but no owner: reload when the active
                    // persona was the evicted member, or when it owns a conversation on that channel.
                    var relevant = evt.MemberId == _activePersonaId.Value
                        || _conversationsList.Any(c => c.ConversationId == evt.ChannelId);
                    if (relevant)
                    {
                        TriggerReload(_activePersonaId.Value);
                    }
                }
            })
            .AddTo(ref _bag);

        // Local group mutations (rename/avatar/description/role/member changes) publish
        // nothing the drain can see — this event is the reload signal. LocalOwnerId covers
        // the committing persona; channel membership covers shared-group vaults where
        // another local persona committed the edit.
        eventSubscriber.ObserveEvent<GroupStateChangedApplicationEvent>()
            .Subscribe(evt =>
            {
                lock (_lock)
                {
                    if (_disposed || !_activePersonaId.HasValue) return;

                    var relevant = evt.LocalOwnerId == _activePersonaId.Value
                        || _conversationsList.Any(c => c.ConversationId == evt.ChannelId);
                    if (relevant)
                    {
                        TriggerReload(_activePersonaId.Value);
                    }
                }
            })
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<ChannelPayloadAppendedEvent>()
            .Subscribe(evt =>
            {
                lock (_lock)
                {
                    if (_disposed || !_activePersonaId.HasValue) return;

                    if (_conversationsList.Any(c => c.ConversationId == evt.ChannelId))
                    {
                        TriggerReload(_activePersonaId.Value);
                    }
                }
            })
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<PeerContactDeletedEvent>()
            .Subscribe(evt =>
            {
                lock (_lock)
                {
                    if (_disposed || !_activePersonaId.HasValue) return;

                    if (evt.OwnerIdentityId == _activePersonaId.Value)
                    {
                        TriggerReload(_activePersonaId.Value);
                    }
                }
            })
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<PersonaRelayUnlinkedEvent>()
            .Subscribe(evt =>
            {
                lock (_lock)
                {
                    if (_disposed || !_activePersonaId.HasValue) return;

                    if (evt.OwnerIdentityId == _activePersonaId.Value)
                    {
                        TriggerReload(_activePersonaId.Value);
                    }
                }
            })
            .AddTo(ref _bag);

        eventSubscriber.ObserveEvent<ChannelHistoryClearedEvent>()
            .Subscribe(evt =>
            {
                lock (_lock)
                {
                    if (_disposed || !_activePersonaId.HasValue) return;

                    if (evt.OwnerIdentityId == _activePersonaId.Value
                        && _conversationsList.Any(c => c.ConversationId == evt.ChannelId))
                    {
                        TriggerReload(_activePersonaId.Value);
                    }
                }
            })
            .AddTo(ref _bag);

        // A2: marking messages read mutates unread state without any ChannelPayloadAppendedEvent
        // (including the LocalOnly receipt path) — reload so the sidebar unread badge, snippet,
        // and PushRelayUnreadCounts refresh immediately.
        eventSubscriber.ObserveEvent<ChannelMessagesReadEvent>()
            .Subscribe(evt =>
            {
                lock (_lock)
                {
                    if (_disposed || !_activePersonaId.HasValue) return;

                    if (evt.OwnerIdentityId == _activePersonaId.Value
                        && _conversationsList.Any(c => c.ConversationId == evt.ChannelId))
                    {
                        TriggerReload(_activePersonaId.Value);
                    }
                }
            })
            .AddTo(ref _bag);

        if (_currentPersonaService.CurrentPersona is { } initialPersona && initialPersona.IdentityId.IsValid)
        {
            _ = LoadConversationsInternalAsync(initialPersona.IdentityId, requireAlreadyActive: false, _disposeCts.Token);
        }

        _currentPersonaService.CurrentPersonaChanged
            .SubscribeAwait(async (persona, ct) =>
            {
                if (persona != null && persona.IdentityId.IsValid)
                {
                    await LoadConversationsInternalAsync(persona.IdentityId, requireAlreadyActive: false, ct).ConfigureAwait(false);
                }
                else
                {
                    CancelAndClearActivePersona();
                }
            }, AwaitOperation.Switch)
            .AddTo(ref _bag);
    }

    public ISynchronizedView<ConversationSummaryModel, ConversationSummaryModel> Conversations => _conversationsView;

    public Task LoadConversationsForPersonaAsync(PublicIdentityId personaId, CancellationToken ct = default)
        => LoadConversationsInternalAsync(personaId, requireAlreadyActive: false, ct);

    private async Task LoadConversationsInternalAsync(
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
                    _conversationsList.Clear();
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

            _logger.LogInformation("Loading conversations for persona {PersonaId}", personaId);

            try
            {
                var (conversations, profiles, avatarByPeer, mutedChannels) =
                    await OffUiThread.RunAsync(t => FetchConversationsAsync(personaId, t), linkedCts.Token)
                        .ConfigureAwait(false);

                // Commit phase: SyncInPlace + model [ObservableProperty] writes run on the
                // UI thread so notifications stay in lockstep with the mutation.
                var committed = await OnUiThread.RunAsync(() =>
                {
                    lock (_lock)
                    {
                        if (_disposed || linkedCts.IsCancellationRequested || _loadGeneration != generation || _activePersonaId != personaId)
                        {
                            return false;
                        }

                        var desired = new List<ConversationSummaryModel>(conversations.Count);
                        foreach (var conv in conversations)
                        {
                            var peerId = conv.RemotePeerId ?? (conv.Kind == ConversationChannelKind.Direct ? conv.LastAuthorId ?? personaId : new PublicIdentityId(conv.ChannelId.Value));
                            var title = profiles.TryGetValue(peerId, out var profile) && !string.IsNullOrWhiteSpace(profile.DisplayName)
                                ? profile.DisplayName
                                : conv.Title;
                            desired.Add(new ConversationSummaryModel(
                                conv.ChannelId,
                                peerId,
                                title,
                                conv.Kind,
                                ConversationRouteType.Relayed,
                                relayId: conv.RelayIdentityId,
                                lastMessageSnippet: conv.LastMessageSnippet,
                                lastActivityUtc: DateTimeOffset.FromUnixTimeMilliseconds((long)conv.LastActivityTimestampUnixMs),
                                unreadCount: conv.UnreadCount,
                                isPendingOutbound: false,
                                deliveryStatus: conv.IsPendingAcceptance ? ConversationDeliveryStatus.Pending : ConversationDeliveryStatus.Connected,
                                avatarHash: conv.AvatarHash,
                                avatarBytes: avatarByPeer.GetValueOrDefault(peerId),
                                isMuted: mutedChannels.Contains(conv.ChannelId)));
                        }
    
                        // Preserve existing pending outbound items that haven't established connection yet
                        foreach (var pending in _conversationsList.Where(c => c.IsPendingOutbound))
                        {
                            if (!desired.Any(c => c.PeerOrGroupId == pending.PeerOrGroupId))
                            {
                                desired.Add(pending);
                            }
                        }
    
                        ObservableListDiff.SyncInPlace(
                            _conversationsList,
                            desired,
                            c => (c.Kind, c.ConversationId, c.PeerOrGroupId, c.RelayId),
                            (existing, wanted) =>
                            {
                                existing.DisplayName = wanted.DisplayName;
                                existing.AvatarHash = wanted.AvatarHash;
                                existing.AvatarBytes = wanted.AvatarBytes;
                                existing.LastMessageSnippet = wanted.LastMessageSnippet;
                                existing.LastActivityUtc = wanted.LastActivityUtc;
                                existing.UnreadCount = wanted.UnreadCount;
                                existing.IsPendingOutbound = wanted.IsPendingOutbound;
                                existing.DeliveryStatus = wanted.DeliveryStatus;
                                existing.IsMuted = wanted.IsMuted;
                            });

                        return true;
                    }
                }, linkedCts.Token).ConfigureAwait(false);

                if (!committed)
                {
                    return;
                }

                PushRelayUnreadCounts();
            }
            catch (OperationCanceledException)
            {
                // Expected when superseded by AwaitOperation.Switch, persona switch, or disposal
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load conversations for persona {PersonaId}", personaId);
            }
        }
    }

    /// <summary>
    /// Vault-bound fetch phase of <see cref="LoadConversationsInternalAsync"/>: runs the
    /// conversation query, peer-profile enrichment, and avatar reads off the UI thread.
    /// List mutation stays on the caller's continuation under <c>_lock</c>.
    /// </summary>
    private async Task<(IReadOnlyList<ConversationSummaryReadModel> Conversations,
                        IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel> Profiles,
                        Dictionary<PublicIdentityId, byte[]?> Avatars,
                        HashSet<ChannelId> MutedChannels)> FetchConversationsAsync(
        PublicIdentityId personaId,
        CancellationToken ct)
    {
        var nowUnixMs = (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var conversations = await _conversationQueryService.GetConversationsAsync(personaId, nowUnixMs, ct).ConfigureAwait(false);

        // Enrich with published peer profiles (display name + avatar PNG); null avatar
        // bytes keep identicon rendering ([UISS-002]).
        var directPeerIds = conversations
            .Where(c => c.Kind == ConversationChannelKind.Direct)
            .Select(c => c.RemotePeerId ?? c.LastAuthorId)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel> profiles =
            new Dictionary<PublicIdentityId, PeerProfileReadModel>();
        if (directPeerIds.Count > 0)
        {
            using var scope = _scopeFactory.CreateScope();
            var profileQuery = scope.ServiceProvider.GetRequiredService<IPeerProfileQueryService>();
            profiles = await profileQuery.GetProfilesAsync(personaId, directPeerIds, ct).ConfigureAwait(false);
        }

        var avatarByPeer = new Dictionary<PublicIdentityId, byte[]?>();
        foreach (var peerId in directPeerIds)
        {
            avatarByPeer[peerId] = await _avatarCache.GetPeerAvatarAsync(personaId, peerId, ct).ConfigureAwait(false);
        }

        // Group avatars ride the same pipeline ([UISS-011]): the hash-keyed cache makes
        // reloads cheap and SyncInPlace never wipes group AvatarBytes to null. Seeded
        // under the synthetic channel-id key the desired build resolves for groups.
        foreach (var conv in conversations.Where(c => c.Kind == ConversationChannelKind.Group))
        {
            avatarByPeer[new PublicIdentityId(conv.ChannelId.Value)] =
                await _groupAvatarCache.GetAvatarAsync(conv.ChannelId, conv.AvatarHash, ct).ConfigureAwait(false);
        }

        var mutedChannels = new HashSet<ChannelId>();
        var nowUtc = _timeProvider.GetUtcNow();
        foreach (var conv in conversations)
        {
            if (await _muteState.IsMutedAsync(personaId, conv.ChannelId, nowUtc, ct).ConfigureAwait(false))
            {
                mutedChannels.Add(conv.ChannelId);
            }
        }

        return (conversations, profiles, avatarByPeer, mutedChannels);
    }

    private void TriggerReload(PublicIdentityId personaId)
    {
        lock (_triggerLock)
        {
            if (_disposed) return;
            _reloadRequests.OnNext(personaId);
        }
    }

    /// <summary>
    /// Aggregates unread counts by owning relay and pushes them onto the Left Rail
    /// ([UISS-005] — ConversationStateService owns the fan-out; RelayStateService never
    /// reads back, keeping the dependency one-directional).
    /// </summary>
    private void PushRelayUnreadCounts()
    {
        Dictionary<PublicIdentityId, int> unreadByRelay;
        PublicIdentityId? activePersona;
        int totalUnread;
        lock (_lock)
        {
            unreadByRelay = _conversationsList
                .Where(c => c.RelayId.HasValue && c.UnreadCount > 0)
                .GroupBy(c => c.RelayId!.Value)
                .ToDictionary(g => g.Key, g => g.Sum(c => c.UnreadCount));
            activePersona = _activePersonaId;
            totalUnread = _conversationsList.Sum(c => c.UnreadCount);
        }

        _relayStateService.SetRelayUnreadCounts(unreadByRelay);

        if (activePersona.HasValue)
        {
            _currentPersonaService.SetPersonaUnreadCount(activePersona.Value, totalUnread);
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
                _conversationsList.Clear();
            }
        });

        oldCts.Cancel();
        oldCts.Dispose();
    }

    public void StagePendingOutbound(OutboundPendingConnectionModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (_disposed) return;

        OnUiThread.Post(() =>
        {
            lock (_lock)
            {
                var existing = _conversationsList.FirstOrDefault(c => c.PeerOrGroupId == model.PeerId);
                if (existing != null)
                {
                    _logger.LogInformation("Peer {PeerId} is already in conversation directory; updating status to Pending", model.PeerId);
                    existing.IsPendingOutbound = true;
                    existing.DeliveryStatus = ConversationDeliveryStatus.Pending;
                    existing.LastMessageSnippet = "Waiting for peer to accept connection request.";
                }
                else
                {
                    _logger.LogInformation("Staging offline peer {PeerId} ({DisplayName}) as pending outbound conversation", model.PeerId, model.DisplayName);
                    var summary = new ConversationSummaryModel(
                        conversationId: null,
                        peerOrGroupId: model.PeerId,
                        displayName: model.DisplayName,
                        kind: ConversationChannelKind.Direct,
                        routeType: ConversationRouteType.Relayed,
                        relayId: model.RelayIdentityId,
                        lastMessageSnippet: "Waiting for peer to accept connection request.",
                        lastActivityUtc: model.InitiatedAtUtc,
                        unreadCount: 0,
                        isPendingOutbound: true,
                        deliveryStatus: ConversationDeliveryStatus.Pending);

                    _conversationsList.Add(summary);
                }
            }
        });
    }

    public void CancelOutboundRequest(PublicIdentityId peerId)
    {
        if (_disposed) return;

        OnUiThread.Post(() =>
        {
            lock (_lock)
            {
                var existing = _conversationsList.FirstOrDefault(c => c.PeerOrGroupId == peerId && c.IsPendingOutbound);
                if (existing != null)
                {
                    _logger.LogInformation("Removing pending outbound conversation for peer {PeerId} on cancellation", peerId);
                    _conversationsList.Remove(existing);
                }
            }
        });
    }

    public bool IsPending(PublicIdentityId peerId)
    {
        lock (_lock)
        {
            return _conversationsList.Any(c => c.PeerOrGroupId == peerId && c.IsPendingOutbound);
        }
    }

    public void RegisterDirectConversation(PublicIdentityId peerId, string displayName, ChannelId? channelId = null)
    {
        if (_disposed || !peerId.IsValid) return;

        OnUiThread.Post(() =>
        {
            lock (_lock)
            {
                var existing = _conversationsList.FirstOrDefault(c => c.PeerOrGroupId == peerId);
                if (existing != null)
                {
                    existing.DisplayName = displayName;
                    existing.IsPendingOutbound = false;
                    existing.DeliveryStatus = ConversationDeliveryStatus.Connected;
                }
                else
                {
                    _conversationsList.Add(new ConversationSummaryModel(
                        channelId ?? ChannelId.New(),
                        peerId,
                        displayName,
                        ConversationChannelKind.Direct,
                        ConversationRouteType.Relayed,
                        relayId: null,
                        lastMessageSnippet: "Direct peer connection active.",
                        lastActivityUtc: _timeProvider.GetUtcNow(),
                        unreadCount: 0,
                        isPendingOutbound: false,
                        deliveryStatus: ConversationDeliveryStatus.Connected));
                }
            }
        });
    }

    public void RegisterRelayedConversation(
        ChannelId channelId,
        string displayName,
        PublicIdentityId relayId,
        bool isGroup = false)
    {
        if (_disposed) return;

        OnUiThread.Post(() =>
        {
            lock (_lock)
            {
                var existing = _conversationsList.FirstOrDefault(c => c.ConversationId == channelId);
                if (existing != null)
                {
                    existing.DisplayName = displayName;
                }
                else
                {
                    _conversationsList.Add(new ConversationSummaryModel(
                        conversationId: channelId,
                        peerOrGroupId: relayId,
                        displayName: displayName,
                        kind: isGroup ? ConversationChannelKind.Group : ConversationChannelKind.Direct,
                        routeType: ConversationRouteType.Relayed,
                        relayId: relayId,
                        lastMessageSnippet: isGroup ? "Group created." : "Relayed connection active.",
                        lastActivityUtc: _timeProvider.GetUtcNow(),
                        unreadCount: 0,
                        isPendingOutbound: false,
                        deliveryStatus: ConversationDeliveryStatus.Connected));
                }
            }
        });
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

        _conversationsView.Dispose();

        personaCtsToDispose.Dispose();
        _disposeCts.Dispose();
    }
}
