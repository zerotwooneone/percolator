namespace Percolator.Desktop.Features.Inspector.Models;

using System;
using System.Collections.Generic;
using System.Linq;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>A selectable disappearing-message timer preset.</summary>
public sealed record DisappearingTimerOption(string Label, uint Seconds)
{
    /// <summary>The "messages never disappear" preset; <c>Seconds == 0</c> clears the timer.</summary>
    public static DisappearingTimerOption Off { get; } = new("Off", 0u);

    public static IReadOnlyList<DisappearingTimerOption> All { get; } = new[]
    {
        Off,
        new DisappearingTimerOption("30 seconds", 30u),
        new DisappearingTimerOption("5 minutes", 300u),
        new DisappearingTimerOption("1 hour", 3600u),
        new DisappearingTimerOption("1 day", 86_400u),
        new DisappearingTimerOption("1 week", 604_800u),
        new DisappearingTimerOption("4 weeks", 2_419_200u)
    };

    /// <summary>
    /// Maps a persisted timer value onto a preset — <c>null</c> selects <see cref="Off"/>;
    /// non-preset durations return <c>null</c> so the combo stays unselected rather than lying.
    /// </summary>
    public static DisappearingTimerOption? ForSeconds(uint? seconds) =>
        All.FirstOrDefault(o => o.Seconds == (seconds ?? 0u));
}

/// <summary>Bindable state for the DirectPeer inspector variant.</summary>
public sealed record DirectPeerInspectorModel
{
    public required PublicIdentityId PeerId { get; init; }
    public required ChannelId ChannelId { get; init; }
    public required string DisplayName { get; init; }
    public string? Bio { get; init; }
    public byte[]? AvatarBytes { get; init; }
    public string? RelayDisplayName { get; init; }
    public PublicIdentityId? RelayIdentityId { get; init; }
    public string? RelayStatusText { get; init; }

    // Verification surface
    public string? FormattedSafetyNumber { get; init; }
    public IdentityVerificationStatus VerificationStatus { get; init; }
    public bool NeedsApproval { get; init; }
    public DateTimeOffset? VerifiedAtUtc { get; init; }
    public byte[]? PinnedPublicKeyBytes { get; init; }
}

/// <summary>One row in the group member roster.</summary>
public sealed record GroupMemberItemModel(
    PublicIdentityId MemberId,
    string DisplayName,
    byte[]? AvatarBytes,
    ChannelRole Role,
    MembershipState State,
    bool CanEvict,
    bool CanPromote = false,
    bool CanDemote = false,
    bool IsDemoteEnabled = true,
    string? DemoteDisabledReason = null)
{
    public bool IsAdmin => Role == ChannelRole.Admin;
    public bool IsActive => State is MembershipState.Active;
    /// <summary>Invited-but-not-yet-joined members render an "Invited" badge in the roster.</summary>
    public bool IsInvited => State is MembershipState.Invited;
}

/// <summary>Bindable state for the Group inspector variant.</summary>
public sealed record GroupInspectorModel
{
    public required ChannelId ChannelId { get; init; }
    public required string Title { get; init; }
    public string? RelayDisplayName { get; init; }
    public PublicIdentityId? RelayIdentityId { get; init; }
    public uint? CurrentEpoch { get; init; }
    public bool IsLocalPersonaAdmin { get; init; }
    public string? Description { get; init; }
    /// <summary>Decrypted group avatar PNG bytes; null renders the identicon fallback.</summary>
    public byte[]? AvatarBytes { get; init; }
    public bool HasAvatar => AvatarBytes is { Length: > 0 };
    public required IReadOnlyList<GroupMemberItemModel> Members { get; init; }
}

/// <summary>Bindable state for the Relay inspector variant.</summary>
public sealed record RelayInspectorModel
{
    public required PublicIdentityId RelayIdentityId { get; init; }
    public required string DisplayName { get; init; }
    public required string EndpointUri { get; init; }
    /// <summary>Bare <c>host:port</c> form of the endpoint (IPv6 bracketed), for clipboard sharing.</summary>
    public string EndpointHostPort { get; init; } = string.Empty;
    public bool IsSelfHosted { get; init; }
    public string StatusText { get; init; } = string.Empty;
    public int LatencyMs { get; init; }
    public string? SigningPublicKeyHex { get; init; }
    public string HostingKindText => IsSelfHosted ? "Self-hosted exchange" : "Remote relay";
}

/// <summary>An uninvited contact offered in the group-invite flyout.</summary>
public sealed record PeerInviteCandidateModel(
    PublicIdentityId PeerId,
    string DisplayName,
    byte[]? AvatarBytes);
