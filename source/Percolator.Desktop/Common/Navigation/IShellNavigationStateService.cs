// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Navigation;

using System;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

/// <summary>
/// Session-scoped presentation state service coordinating navigation targets across the Left Rail,
/// Right Sidebar conversations, and Right-Anchored Inspector Drawer.
/// </summary>
public interface IShellNavigationStateService : IDisposable
{
    /// <summary>
    /// Current selection in the Left Sidebar (<see cref="LeftRailTarget.NoneTarget"/> or a specific Relay).
    /// </summary>
    ReadOnlyReactiveProperty<LeftRailTarget> ActiveLeftRailTarget { get; }

    /// <summary>
    /// Current conversation ID selected in the Right Sidebar (null if none selected).
    /// </summary>
    ReadOnlyReactiveProperty<ChannelId?> SelectedConversationId { get; }

    /// <summary>
    /// Which surface occupies the main content area (conversation/Welcome vs. Pending Requests).
    /// </summary>
    ReadOnlyReactiveProperty<MainPaneKind> ActiveMainPane { get; }

    /// <summary>
    /// True when the right-anchored inspector slide-over panel is open.
    /// </summary>
    ReadOnlyReactiveProperty<bool> IsInspectorOpen { get; }

    /// <summary>
    /// Active target (peer, relay, or group) being inspected in the inspector drawer.
    /// </summary>
    ReadOnlyReactiveProperty<InspectorTarget?> ActiveInspectorTarget { get; }

    /// <summary>
    /// True when the chats sidebar (right pane listing conversations) is open.
    /// </summary>
    ReadOnlyReactiveProperty<bool> IsChatsSidebarOpen { get; }

    void NavigateLeftRail(LeftRailTarget target);
    void ClearLeftRailSelection();
    void NavigateToRelay(PublicIdentityId relayId, bool expandSidebar = true);
    void SelectConversation(ChannelId? conversationId);
    void OpenPendingRequests();
    void OpenInspector(InspectorTarget target);
    void CloseInspector();
    void ToggleInspector();
    void SetChatsSidebarOpen(bool isOpen);
    void ToggleChatsSidebar();
}
