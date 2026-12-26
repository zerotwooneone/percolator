using Microsoft.Extensions.DependencyInjection;
using Percolator.Application.Identities;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Default <see cref="IPersonaDirectory"/>: resolved from the authenticated session
/// container, so the vault's encrypted repositories arrive as constructor dependencies.
/// There is no sessionless path — the decoy vault produced by duress activation is a real
/// vault and is driven through the same session plumbing as any other.
/// </summary>
public sealed class PersonaDirectoryService : IPersonaDirectory
{
    public const int DefaultPreferredPort = 5100;

    private readonly IIdentityProfileRepository _profiles;
    private readonly ILocalIdentityKeyStore _keys;
    private readonly IDesktopSettingsRepository _settings;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IRelayDirectory _relayDirectory;

    public PersonaDirectoryService(
        IIdentityProfileRepository profiles,
        ILocalIdentityKeyStore keys,
        IDesktopSettingsRepository settings,
        IServiceScopeFactory scopeFactory,
        IRelayDirectory relayDirectory)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
    }

    public async Task<IReadOnlyList<PersonaDirectoryEntry>> ListAsync(
        CancellationToken ct = default)
    {
        var profiles = await _profiles.GetAllAsync(ct).ConfigureAwait(false);
        var settings = (await _settings.GetAllAsync(ct).ConfigureAwait(false))
            .ToDictionary(s => s.IdentityId, s => s.Settings);

        return profiles
            .Where(p => p.Role == IdentityRole.UserPersona)
            .Select(p => ToEntry(p, settings))
            .OrderBy(e => e.SidebarOrder)
            .ThenBy(e => e.DisplayName, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<PersonaDirectoryEntry> CreateAsync(
        PublicIdentityId identityId,
        string displayName,
        int preferredPort,
        CancellationToken ct = default)
    {
        var trimmed = (displayName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Display name cannot be whitespace.", nameof(displayName));
        }

        using var scope = _scopeFactory.CreateScope();
        var provisioning = scope.ServiceProvider.GetRequiredService<IPersonaProvisioningService>();
        var res = await provisioning.ProvisionUserPersonaAsync(identityId, trimmed, DeviceId.Primary, ct)
            .ConfigureAwait(false);
        if (res.IsFailure)
        {
            throw new InvalidOperationException(res.Error.Description);
        }

        var existingSettings = await _settings.GetAsync(identityId.Value, ct).ConfigureAwait(false);
        var order = existingSettings?.SidebarOrder
            ?? (await _settings.GetAllAsync(ct).ConfigureAwait(false)).Count;
        var settingsEntity = new IdentityLaunchSettings(preferredPort, null, false, order);
        await _settings.SaveAsync(identityId.Value, settingsEntity, ct).ConfigureAwait(false);

        return new PersonaDirectoryEntry(
            identityId, trimmed, preferredPort, null, false, order);
    }

    public async Task RenameAsync(
        PublicIdentityId identityId,
        string displayName,
        CancellationToken ct = default)
    {
        var trimmed = (displayName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Display name cannot be whitespace.", nameof(displayName));
        }

        var relays = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        if (relays.Any(r => r.LinkedOwnerIdentityIds.Contains(identityId)))
        {
            using var scope = _scopeFactory.CreateScope();
            var profileSyncWorkflow = scope.ServiceProvider.GetRequiredService<IProfileSyncWorkflow>();
            var publishRes = await profileSyncWorkflow.PublishOwnProfileAsync(
                new PublishOwnProfileCommand(
                    identityId,
                    trimmed,
                    UpdateStatusBio: false,
                    UpdateAvatar: false,
                    AdvanceRevision: true),
                ct).ConfigureAwait(false);
            if (publishRes.IsFailure)
            {
                throw new InvalidOperationException(publishRes.Error!.Description);
            }

            return;
        }

        var existing = await _profiles.GetByIdAsync(identityId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Persona no longer exists.");

        var renameResult = existing.Rename(trimmed);
        if (renameResult.IsFailure)
        {
            throw new InvalidOperationException(renameResult.Error!.Description);
        }

        await _profiles.SaveAsync(existing, ct).ConfigureAwait(false);
    }

    public async Task ShredAndDeleteAsync(
        PublicIdentityId identityId,
        CancellationToken ct = default)
    {
        await _keys.DeleteIdentityKeysAsync(identityId, ct).ConfigureAwait(false);
        await _profiles.DeleteAsync(identityId, ct).ConfigureAwait(false);
        await _settings.DeleteAsync(identityId.Value, ct).ConfigureAwait(false);
    }

    private PersonaDirectoryEntry ToEntry(
        IdentityProfile profile,
        IReadOnlyDictionary<PublicIdentityId, IdentityLaunchSettings> settings)
    {
        var entity = settings.TryGetValue(profile.Id, out var s) ? s : null;
        return new PersonaDirectoryEntry(
            profile.Id,
            profile.DisplayName,
            entity?.PreferredPort ?? DefaultPreferredPort,
            entity?.LastBoundPort,
            entity?.AutoStart ?? false,
            entity?.SidebarOrder ?? int.MaxValue);
    }
}
