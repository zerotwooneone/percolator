using Percolator.Desktop.Features.Startup.Models;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Presentation-facing persona facade ([VM-004], [VM-006]): ViewModels stay free of
/// session internals and write-side aggregates. Resolves from the authenticated session
/// container — including the decoy session produced by duress activation, which is a real
/// vault session so personas created during duress persist and subsequent duress logins
/// look authentic.
/// </summary>
public interface IPersonaDirectory
{
    /// <summary>Lists personas merged with their desktop launch settings, ordered for display.</summary>
    Task<IReadOnlyList<PersonaDirectoryEntry>> ListAsync(CancellationToken ct = default);

    /// <summary>
    /// Generates a fresh identity keypair and persists the persona profile, keys, and
    /// initial launch settings.
    /// </summary>
    Task<PersonaDirectoryEntry> CreateAsync(
        PublicIdentityId identityId,
        string displayName,
        string? statusBio,
        byte[]? avatarPng,
        CancellationToken ct = default);

    /// <summary>
    /// Updates an existing persona's published profile (display name, bio, avatar) and
    /// broadcasts to linked relays when present; unlinked personas save locally only.
    /// </summary>
    Task UpdateProfileAsync(
        PublicIdentityId identityId,
        string displayName,
        string? statusBio,
        byte[]? avatarPng,
        CancellationToken ct = default);

    /// <summary>
    /// Permanently removes the persona: identity keys, profile row, and launch settings.
    /// </summary>
    Task ShredAndDeleteAsync(PublicIdentityId identityId, CancellationToken ct = default);
}
