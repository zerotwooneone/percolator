// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Application.Connections.Events;
using Percolator.Desktop.Common;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.PluginSdk.Events;
using R3;

/// <summary>
/// Session-scoped factory managing bounded LRU-cached child DI scopes and ViewModels
/// for active conversations ([DEC-LRU-SESSION-SCOPES], [UISS-007]).
/// </summary>
public sealed class SessionScopeFactory : ISessionScopeFactory
{
    private const int MaxCachedScopes = 5;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly ILogger<SessionScopeFactory> _logger;
    private readonly IDisposable _personaSubscription;
    private DisposableBag _eventBag;

    private readonly object _lock = new();
    private readonly Dictionary<ChannelId, (IServiceScope Scope, ChatViewModel ViewModel, LinkedListNode<ChannelId> Node)> _cache = new();
    private readonly LinkedList<ChannelId> _lruList = new();
    private bool _isDisposed;

    public SessionScopeFactory(
        IServiceScopeFactory scopeFactory,
        ICurrentPersonaService currentPersonaService,
        IEventSubscriber eventSubscriber,
        ILogger<SessionScopeFactory> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        ArgumentNullException.ThrowIfNull(eventSubscriber);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _personaSubscription = _currentPersonaService.CurrentPersonaChanged
            .Subscribe(_ => ClearAll());

        eventSubscriber.ObserveEvent<PeerContactDeletedEvent>()
            .Subscribe(evt =>
            {
                foreach (var channelId in evt.DeletedChannelIds)
                {
                    EvictChat(channelId);
                }
            })
            .AddTo(ref _eventBag);

        eventSubscriber.ObserveEvent<PersonaRelayUnlinkedEvent>()
            .Subscribe(evt =>
            {
                foreach (var channelId in evt.RemovedChannelIds)
                {
                    EvictChat(channelId);
                }
            })
            .AddTo(ref _eventBag);

        // Leaving or being evicted from a group must tear down its cached chat scope — but only
        // when the removed member is the active persona; another member's eviction must not kill
        // our live session while we remain in the group.
        eventSubscriber.ObserveEvent<GroupMemberRemovedApplicationEvent>()
            .Subscribe(evt =>
            {
                if (evt.MemberId == _currentPersonaService.CurrentPersona?.IdentityId)
                {
                    EvictChat(evt.ChannelId);
                }
            })
            .AddTo(ref _eventBag);

        eventSubscriber.ObserveEvent<ChannelHistoryClearedEvent>()
            .Subscribe(evt =>
            {
                ChatViewModel? cached;
                lock (_lock)
                {
                    cached = _cache.TryGetValue(evt.ChannelId, out var entry) ? entry.ViewModel : null;
                }

                cached?.TriggerMessageReload();
            })
            .AddTo(ref _eventBag);

        eventSubscriber.ObserveEvent<ChannelPayloadAppendedEvent>()
            .Subscribe(evt =>
            {
                ChatViewModel? cached;
                lock (_lock)
                {
                    cached = _cache.TryGetValue(evt.ChannelId, out var entry) ? entry.ViewModel : null;
                }

                cached?.TriggerMessageReload();
            })
            .AddTo(ref _eventBag);
    }

    public ChatViewModel GetOrCreateChatViewModel(ChannelId channelId)
    {
        (IServiceScope Scope, ChatViewModel ViewModel)? evicted = null;

        lock (_lock)
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(SessionScopeFactory));
            }

            if (_cache.TryGetValue(channelId, out var entry))
            {
                // Move to MRU (front of list)
                _lruList.Remove(entry.Node);
                _lruList.AddFirst(entry.Node);
                return entry.ViewModel;
            }

            // Evict the LRU scope if at or above capacity — but never one that still owns
            // live transfers. Disposal runs ChatViewModel.DisposeCore → TeardownTransfersOnLock,
            // which cancels every in-flight/seeding transfer, so capacity eviction walks the
            // LRU list oldest→newest and picks the first scope whose ViewModel reports no
            // in-flight or seeding transfers (the exact predicate teardown would cancel).
            // The transfer engine itself is the session-level ITransferSessionRuntime
            // singleton, so a surviving scope keeps its transfers alive until they settle;
            // surplus entries simply extend past MaxCachedScopes and evict on a later call.
            if (_cache.Count >= MaxCachedScopes)
            {
                var candidateNode = _lruList.Last;
                while (candidateNode != null)
                {
                    var candidateChannelId = candidateNode.Value;
                    var older = candidateNode.Previous;
                    if (_cache.TryGetValue(candidateChannelId, out var candidate)
                        && !HasLiveTransfers(candidate.ViewModel))
                    {
                        _cache.Remove(candidateChannelId);
                        _lruList.Remove(candidateNode);
                        evicted = (candidate.Scope, candidate.ViewModel);
                        _logger.LogDebug("Evicting LRU chat session for channel {ChannelId}", candidateChannelId);
                        break;
                    }

                    candidateNode = older;
                }

                if (evicted == null)
                {
                    _logger.LogDebug(
                        "All {Count} cached chat sessions report live transfers; cache temporarily exceeds MaxCachedScopes={Max}",
                        _cache.Count, MaxCachedScopes);
                }
            }

            var scope = _scopeFactory.CreateScope();
            ChatViewModel viewModel;
            try
            {
                viewModel = ActivatorUtilities.CreateInstance<ChatViewModel>(scope.ServiceProvider, channelId);
            }
            catch (Exception ex)
            {
                scope.Dispose();
                _logger.LogError(ex, "Failed to instantiate ChatViewModel for channel {ChannelId}", channelId);
                throw;
            }

            var node = new LinkedListNode<ChannelId>(channelId);
            _lruList.AddFirst(node);
            _cache[channelId] = (scope, viewModel, node);

            // Dispose evicted scope out of critical path later
            if (evicted != null)
            {
                DisposeScopeEntry(evicted.Value.Scope, evicted.Value.ViewModel);
            }

            return viewModel;
        }
    }

    public void EvictChat(ChannelId channelId)
    {
        (IServiceScope Scope, ChatViewModel ViewModel)? toDispose = null;

        lock (_lock)
        {
            if (_cache.TryGetValue(channelId, out var entry))
            {
                _cache.Remove(channelId);
                _lruList.Remove(entry.Node);
                toDispose = (entry.Scope, entry.ViewModel);
            }
        }

        if (toDispose != null)
        {
            DisposeScopeEntry(toDispose.Value.Scope, toDispose.Value.ViewModel);
        }
    }

    public void ClearAll()
    {
        List<(IServiceScope Scope, ChatViewModel ViewModel)> toDispose;

        lock (_lock)
        {
            toDispose = new List<(IServiceScope Scope, ChatViewModel ViewModel)>(_cache.Count);
            foreach (var kvp in _cache.Values)
            {
                toDispose.Add((kvp.Scope, kvp.ViewModel));
            }

            _cache.Clear();
            _lruList.Clear();
        }

        foreach (var (scope, vm) in toDispose)
        {
            DisposeScopeEntry(scope, vm);
        }
    }

    /// <summary>
    /// True when the ViewModel's transfer list contains any session the eviction-time
    /// teardown (<c>ChatViewModel.TeardownTransfersOnLock</c>) would cancel —
    /// <c>IsInFlight</c> or <c>IsSeeding</c>. Reads only the ViewModel's own transfer
    /// projection, so a session the ViewModel has not yet observed is never counted —
    /// the same blind spot teardown itself has. A mid-enumeration mutation by the UI
    /// thread is treated as "live" (conservative: defer eviction rather than cancel).
    /// </summary>
    private bool HasLiveTransfers(ChatViewModel viewModel)
    {
        try
        {
            foreach (var transfer in viewModel.Transfers)
            {
                if (transfer.IsInFlight || transfer.IsSeeding)
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex,
                "Transfer list mutated during eviction check for channel {ChannelId}; treating scope as live",
                viewModel.ChannelId);
            return true;
        }

        return false;
    }

    private void DisposeScopeEntry(IServiceScope scope, ChatViewModel viewModel)
    {
        try
        {
            viewModel.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error disposing ChatViewModel for channel {ChannelId}", viewModel.ChannelId);
        }

        try
        {
            scope.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error disposing child DI scope for channel {ChannelId}", viewModel.ChannelId);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
        }

        _personaSubscription.Dispose();
        _eventBag.Dispose();
        ClearAll();
    }
}
