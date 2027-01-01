// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Navigation;

using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using Percolator.Application.Connections.Events;
using Percolator.Desktop.Common;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;
using R3;

/// <summary>
/// Free-threaded UI state service managing navigation targets across the Left Rail,
/// Right Sidebar, and Inspector Drawer ([UISS-001], [UISS-002]).
/// </summary>
public sealed class ShellNavigationStateService : IShellNavigationStateService
{
    private readonly ILogger<ShellNavigationStateService> _logger;
    private readonly object _gate = new();

    private readonly ReactiveProperty<LeftRailTarget> _activeLeftRailTarget = new(LeftRailTarget.None);
    private readonly ReactiveProperty<ChannelId?> _selectedConversationId = new(null);
    private readonly ReactiveProperty<MainPaneKind> _activeMainPane = new(MainPaneKind.Conversation);
    private readonly ReactiveProperty<bool> _isInspectorOpen = new(false);
    private readonly ReactiveProperty<InspectorTarget?> _activeInspectorTarget = new(null);
    private readonly ReactiveProperty<bool> _isChatsSidebarOpen = new(true);

    private DisposableBag _eventBag;
    private bool _disposed;

    public ShellNavigationStateService(
        IEventSubscriber eventSubscriber,
        ILogger<ShellNavigationStateService> logger)
    {
        ArgumentNullException.ThrowIfNull(eventSubscriber);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        // A deleted peer or unlinked relay removes the channel under the open conversation.
        eventSubscriber.ObserveEvent<PeerContactDeletedEvent>()
            .Subscribe(evt => ClearSelectionIfRemoved(evt.DeletedChannelIds))
            .AddTo(ref _eventBag);

        eventSubscriber.ObserveEvent<PersonaRelayUnlinkedEvent>()
            .Subscribe(evt => ClearSelectionIfRemoved(evt.RemovedChannelIds))
            .AddTo(ref _eventBag);
    }

    private void ClearSelectionIfRemoved(IReadOnlyList<ChannelId> removedChannelIds)
    {
        lock (_gate)
        {
            var selected = _selectedConversationId.Value;
            if (selected.HasValue)
            {
                foreach (var channelId in removedChannelIds)
                {
                    if (channelId == selected.Value)
                    {
                        _logger.LogInformation("Clearing conversation selection: channel {ChannelId} was removed", channelId);
                        _selectedConversationId.Value = null;
                        return;
                    }
                }
            }
        }
    }

    public ReadOnlyReactiveProperty<LeftRailTarget> ActiveLeftRailTarget => _activeLeftRailTarget;
    public ReadOnlyReactiveProperty<ChannelId?> SelectedConversationId => _selectedConversationId;
    public ReadOnlyReactiveProperty<MainPaneKind> ActiveMainPane => _activeMainPane;
    public ReadOnlyReactiveProperty<bool> IsInspectorOpen => _isInspectorOpen;
    public ReadOnlyReactiveProperty<InspectorTarget?> ActiveInspectorTarget => _activeInspectorTarget;
    public ReadOnlyReactiveProperty<bool> IsChatsSidebarOpen => _isChatsSidebarOpen;

    public void NavigateLeftRail(LeftRailTarget target)
    {
        if (_disposed) return;
        ArgumentNullException.ThrowIfNull(target);

        bool changed = false;
        lock (_gate)
        {
            if (!_activeLeftRailTarget.Value.Equals(target))
            {
                _logger.LogInformation("Navigating Left Rail to {Target}", target);
                changed = true;
            }
        }

        if (changed)
        {
            _activeLeftRailTarget.Value = target;
        }
    }

    public void ClearLeftRailSelection()
    {
        NavigateLeftRail(LeftRailTarget.None);
    }

    public void NavigateToRelay(PublicIdentityId relayId, bool expandSidebar = true)
    {
        if (!relayId.IsValid) return;
        NavigateLeftRail(LeftRailTarget.Relay(relayId));
        if (expandSidebar)
        {
            SetChatsSidebarOpen(true);
        }
    }

    public void SelectConversation(ChannelId? conversationId)
    {
        if (_disposed) return;

        bool changed = false;
        lock (_gate)
        {
            if (_selectedConversationId.Value != conversationId)
            {
                _logger.LogInformation("Selected conversation changed to {ConversationId}", conversationId?.ToString() ?? "None");
                changed = true;
            }
        }

        if (changed)
        {
            _selectedConversationId.Value = conversationId;
        }

        _activeMainPane.Value = MainPaneKind.Conversation;
    }

    public void OpenPendingRequests()
    {
        if (_disposed) return;

        lock (_gate)
        {
            _logger.LogInformation("Opening Pending Requests pane");
        }

        _selectedConversationId.Value = null;
        _activeMainPane.Value = MainPaneKind.PendingRequests;
    }

    public void OpenInspector(InspectorTarget target)
    {
        if (_disposed) return;
        ArgumentNullException.ThrowIfNull(target);

        lock (_gate)
        {
            _logger.LogInformation("Opening Inspector for {Kind}:{TargetId}", target.Kind, target.TargetId);
        }

        _activeInspectorTarget.Value = target;
        _isInspectorOpen.Value = true;
    }

    public void CloseInspector()
    {
        if (_disposed) return;

        lock (_gate)
        {
            _logger.LogInformation("Closing Inspector drawer");
        }

        _isInspectorOpen.Value = false;
    }

    public void ToggleInspector()
    {
        if (_disposed) return;

        bool nextState;
        lock (_gate)
        {
            nextState = !_isInspectorOpen.Value;
        }

        _isInspectorOpen.Value = nextState;
    }

    public void SetChatsSidebarOpen(bool isOpen)
    {
        if (_disposed) return;

        bool changed = false;
        lock (_gate)
        {
            if (_isChatsSidebarOpen.Value != isOpen)
            {
                _logger.LogInformation("Chats sidebar {State}", isOpen ? "opened" : "collapsed");
                changed = true;
            }
        }

        if (changed)
        {
            _isChatsSidebarOpen.Value = isOpen;
        }
    }

    public void ToggleChatsSidebar()
    {
        if (_disposed) return;

        bool nextState;
        lock (_gate)
        {
            nextState = !_isChatsSidebarOpen.Value;
        }

        _isChatsSidebarOpen.Value = nextState;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _eventBag.Dispose();
        _activeLeftRailTarget.Dispose();
        _selectedConversationId.Dispose();
        _activeMainPane.Dispose();
        _isInspectorOpen.Dispose();
        _activeInspectorTarget.Dispose();
        _isChatsSidebarOpen.Dispose();
    }
}
