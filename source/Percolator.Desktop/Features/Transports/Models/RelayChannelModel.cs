// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.Models;

using CommunityToolkit.Mvvm.ComponentModel;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>
/// Connection and operational health status for a registered relay.
/// </summary>
public enum RelayConnectionStatus
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Failed
}

/// <summary>
/// Presentation model representing a configured relay (post office) in the Left Rail ([INV-DESKTOP-PRESENTATION-MODELS]).
/// </summary>
public sealed partial class RelayChannelModel : RelayRailItemModel
{
    public PublicIdentityId RelayIdentityId { get; }
    public RelayEndpoint Endpoint { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTipText))]
    private string _displayName;

    [ObservableProperty]
    private RelayConnectionStatus _status;

    [ObservableProperty]
    private int _latencyMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    private int _unreadCount;

    /// <summary>True when one or more unread messages exist on this relay.</summary>
    public bool HasUnread => UnreadCount > 0;

    [ObservableProperty]
    private int _displayOrder;

    [ObservableProperty]
    private bool _isLocalRelayHost;

    /// <summary>True when this relay is the active Left Rail selection (drives the selection pill).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTipText))]
    private bool _isSelected;

    /// <summary>First 8 hex chars of the relay identity — disambiguates same-endpoint registrations.</summary>
    public string ShortRelayId => RelayIdentityId.Value.ToString("N")[..8];

    /// <summary>
    /// Tooltip: name + endpoint + short relay id. Two distinct <see cref="RelayIdentityId"/>s
    /// can legitimately share an endpoint (relay re-key) — the id lets the user tell them apart.
    /// The active tile also advertises the re-click collapse gesture (UI-7).
    /// </summary>
    public string ToolTipText =>
        $"{DisplayName} ({Endpoint.HostPort}) — relay {ShortRelayId}"
        + (IsSelected ? " · click again to collapse chats" : string.Empty);

    public RelayChannelModel(
        PublicIdentityId relayIdentityId,
        string displayName,
        RelayEndpoint endpoint,
        RelayConnectionStatus status = RelayConnectionStatus.Disconnected,
        int latencyMs = 0,
        int unreadCount = 0,
        int displayOrder = 0,
        bool isLocalRelayHost = false)
    {
        RelayIdentityId = relayIdentityId;
        _displayName = string.IsNullOrWhiteSpace(displayName) ? endpoint.ToString() : displayName;
        Endpoint = endpoint;
        _status = status;
        _latencyMs = latencyMs;
        _unreadCount = unreadCount;
        _displayOrder = displayOrder;
        _isLocalRelayHost = isLocalRelayHost;
    }
}
