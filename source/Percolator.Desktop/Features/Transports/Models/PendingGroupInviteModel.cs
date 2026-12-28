// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

namespace Percolator.Desktop.Features.Transports.Models;

/// <summary>
/// Presentation model representing a pending Group V2 invitation staged in the silent
/// pending requests queue awaiting explicit user consent (Accept / Decline).
/// </summary>
public sealed record PendingGroupInviteModel(
    InvitationId InvitationId,
    ChannelId TargetGroupChannelId,
    string GroupName,
    PublicIdentityId InviterId,
    string InviterDisplayName,
    byte[]? InviterAvatarBytes,
    string? RelayEndpoint,
    PublicIdentityId? RelayIdentityId,
    DateTimeOffset ExpiresAtUtc);
