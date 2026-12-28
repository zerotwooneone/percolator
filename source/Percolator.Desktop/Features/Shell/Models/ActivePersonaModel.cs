// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Percolator.Domain.Identities;

namespace Percolator.Desktop.Features.Shell.Models;

/// <summary>
/// Immutable presentation snapshot of the currently active desktop persona
/// (INV-DESKTOP-PRESENTATION-MODELS, VM-006). A null <see cref="AvatarBytes"/> keeps the
/// existing <c>PeerAvatar</c>/<c>IdenticonModel</c> rendering.
/// </summary>
public sealed record ActivePersonaModel(
    PublicIdentityId IdentityId,
    string DisplayName,
    string? StatusBio = null,
    byte[]? AvatarBytes = null,
    int UnreadCount = 0)
{
    /// <summary>True when this persona has unread conversations (switcher badge).</summary>
    public bool HasUnread => UnreadCount > 0;
}
