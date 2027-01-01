// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Models;

using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>
/// Delivery state for outbound connection attempts and conversation reachability.
/// </summary>
public enum ConversationDeliveryStatus
{
    None,
    Pending,
    Connected,
    Failed
}

/// <summary>
/// Presentation model representing an active conversation or pending connection in the Right Sidebar ([INV-DESKTOP-PRESENTATION-MODELS]).
/// </summary>
public sealed partial class ConversationSummaryModel : ObservableObject
{
    public ChannelId? ConversationId { get; }
    public PublicIdentityId PeerOrGroupId { get; }
    public ConversationChannelKind Kind { get; }
    public PublicIdentityId? RelayId { get; }

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private string? _avatarHash;

    /// <summary>Peer-published PNG avatar; null falls back to identicon rendering ([UISS-002]).</summary>
    [ObservableProperty]
    private byte[]? _avatarBytes;

    [ObservableProperty]
    private string _lastMessageSnippet;

    [ObservableProperty]
    private DateTimeOffset _lastActivityUtc;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    private int _unreadCount;

    public bool HasUnread => UnreadCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected))]
    private bool _isPendingOutbound;

    public bool IsConnected => !IsPendingOutbound;

    [ObservableProperty]
    private ConversationDeliveryStatus _deliveryStatus;

    /// <summary>Row-highlight flag for ItemsRepeater-based sidebar lists ([VIEW-005]).</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Mute flag enriched canonically by ConversationStateService ([UISS-011]);
    /// drives the sidebar Mute/Unmute menu label.</summary>
    [ObservableProperty]
    private bool _isMuted;

    /// <summary>Pin flag enriched canonically by ConversationStateService ([UISS-011]);
    /// pinned rows sort above unpinned rows in the unified sidebar list.</summary>
    [ObservableProperty]
    private bool _isPinned;

    public bool IsDirect => Kind == ConversationChannelKind.Direct;
    public bool IsGroup => Kind == ConversationChannelKind.Group;

    public ConversationSummaryModel(
        ChannelId? conversationId,
        PublicIdentityId peerOrGroupId,
        string displayName,
        ConversationChannelKind kind,
        PublicIdentityId? relayId,
        string lastMessageSnippet,
        DateTimeOffset lastActivityUtc,
        int unreadCount = 0,
        bool isPendingOutbound = false,
        ConversationDeliveryStatus deliveryStatus = ConversationDeliveryStatus.None,
        string? avatarHash = null,
        byte[]? avatarBytes = null,
        bool isMuted = false,
        bool isPinned = false)
    {
        ConversationId = conversationId;
        PeerOrGroupId = peerOrGroupId;
        Kind = kind;
        _displayName = string.IsNullOrWhiteSpace(displayName) ? $"Peer {peerOrGroupId.Value:N}"[..12] : displayName;
        RelayId = relayId;
        _lastMessageSnippet = lastMessageSnippet;
        _lastActivityUtc = lastActivityUtc;
        _unreadCount = unreadCount;
        _isPendingOutbound = isPendingOutbound;
        _deliveryStatus = deliveryStatus;
        _avatarHash = avatarHash;
        _avatarBytes = avatarBytes;
        _isMuted = isMuted;
        _isPinned = isPinned;
    }
}
