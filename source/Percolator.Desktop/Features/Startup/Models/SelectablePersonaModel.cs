// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using CommunityToolkit.Mvvm.ComponentModel;
using Percolator.Desktop.Common.Services;
using Percolator.Domain.Identities;

namespace Percolator.Desktop.Features.Startup.Models;

/// <summary>Visual state of a persona card's port pill ([INV-DESKTOP-STEALTH-ACTIVATION-GATE]).</summary>
public enum PortStatus
{
    /// <summary>Preferred port is free — green pill.</summary>
    Ready,

    /// <summary>Preferred port taken, a replacement was found — orange pill.</summary>
    AutoSelected,

    /// <summary>No free port in the activation range — red pill, blocks launch.</summary>
    Unavailable
}

/// <summary>
/// Flat, immutable snapshot of a persona merged with its desktop launch settings —
/// the read projection consumed by the Identity Gate ([VM-006]).
/// </summary>
public sealed record PersonaDirectoryEntry(
    PublicIdentityId IdentityId,
    string DisplayName,
    int PreferredPort,
    int? LastBoundPort,
    bool AutoStart,
    int SidebarOrder,
    string? StatusBio = null,
    byte[]? AvatarPng = null);

/// <summary>
/// A persona handed to the window handoff coordinator at launch. Personas bind no
/// listening port — only self-hosted exchanges lease ports ([INV-DESKTOP-TWO-STAGE-HANDOFF]).
/// </summary>
public sealed record PersonaLaunchDescriptor(
    PublicIdentityId IdentityId,
    string DisplayName);

/// <summary>
/// Observable persona-card presentation model for Screen 2A: identity summary, selection
/// state, and the derived avatar. Personas lease no ports — probing stays in
/// <c>IdentityGateViewModel</c> only for self-hosted exchanges ([VM-013]).
/// </summary>
public sealed partial class SelectablePersonaModel : ObservableObject
{
    private readonly Action<SelectablePersonaModel> _notifyChanged;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private int _preferredPort;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Persona-published PNG avatar; null falls back to the identicon tile ([UISS-002]).</summary>
    [ObservableProperty]
    private byte[]? _avatarBytes;

    [ObservableProperty]
    private string? _statusBio;

    public SelectablePersonaModel(
        PersonaDirectoryEntry entry,
        IdenticonModel identicon,
        Action<SelectablePersonaModel>? notifyChanged = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(identicon);

        IdentityId = entry.IdentityId;
        _displayName = entry.DisplayName;
        _preferredPort = entry.PreferredPort;
        LastBoundPort = entry.LastBoundPort;
        AutoStart = entry.AutoStart;
        Avatar = AvatarPresentation.FromIdenticon(identicon);
        _avatarBytes = entry.AvatarPng;
        _statusBio = entry.StatusBio;
        _notifyChanged = notifyChanged ?? (_ => { });
    }

    public PublicIdentityId IdentityId { get; }
    public int? LastBoundPort { get; }
    public bool AutoStart { get; }

    public AvatarPresentation Avatar { get; }

    partial void OnIsSelectedChanged(bool value) => _notifyChanged(this);
}
