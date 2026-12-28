using Microsoft.Extensions.DependencyInjection;
using Percolator.Application.Identities;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Threading;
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
    private readonly IDesktopSettingsRepository _settings;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IPersonaDeletionWorkflow _personaDeletionWorkflow;

    public PersonaDirectoryService(
        IIdentityProfileRepository profiles,
        IDesktopSettingsRepository settings,
        IServiceScopeFactory scopeFactory,
        IPersonaDeletionWorkflow personaDeletionWorkflow)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _personaDeletionWorkflow = personaDeletionWorkflow ?? throw new ArgumentNullException(nameof(personaDeletionWorkflow));
    }

    public Task<IReadOnlyList<PersonaDirectoryEntry>> ListAsync(
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(ListCoreAsync, ct);

    private async Task<IReadOnlyList<PersonaDirectoryEntry>> ListCoreAsync(
        CancellationToken ct)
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

    public Task<PersonaDirectoryEntry> CreateAsync(
        PublicIdentityId identityId,
        string displayName,
        string? statusBio,
        byte[]? avatarPng,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => CreateCoreAsync(identityId, displayName, statusBio, avatarPng, t), ct);

    private async Task<PersonaDirectoryEntry> CreateCoreAsync(
        PublicIdentityId identityId,
        string displayName,
        string? statusBio,
        byte[]? avatarPng,
        CancellationToken ct)
    {
        var trimmed = (displayName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Display name cannot be whitespace.", nameof(displayName));
        }

        using (var scope = _scopeFactory.CreateScope())
        {
            var provisioning = scope.ServiceProvider.GetRequiredService<IPersonaProvisioningService>();
            var res = await provisioning.ProvisionUserPersonaAsync(identityId, trimmed, DeviceId.Primary, ct)
                .ConfigureAwait(false);
            if (res.IsFailure)
            {
                throw new InvalidOperationException(res.Error.Description);
            }
        }

        var existingSettings = await _settings.GetAsync(identityId.Value, ct).ConfigureAwait(false);
        var order = existingSettings?.SidebarOrder
            ?? (await _settings.GetAllAsync(ct).ConfigureAwait(false)).Count;
        var settingsEntity = new IdentityLaunchSettings(DefaultPreferredPort, null, false, order);
        await _settings.SaveAsync(identityId.Value, settingsEntity, ct).ConfigureAwait(false);

        if (statusBio is not null || avatarPng is not null)
        {
            await UpdateProfileCoreAsync(identityId, trimmed, statusBio, avatarPng, ct).ConfigureAwait(false);
        }

        return new PersonaDirectoryEntry(
            identityId, trimmed, false, order,
            statusBio, avatarPng);
    }

    public Task UpdateProfileAsync(
        PublicIdentityId identityId,
        string displayName,
        string? statusBio,
        byte[]? avatarPng,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => UpdateProfileCoreAsync(identityId, displayName, statusBio, avatarPng, t), ct);

    private async Task UpdateProfileCoreAsync(
        PublicIdentityId identityId,
        string displayName,
        string? statusBio,
        byte[]? avatarPng,
        CancellationToken ct)
    {
        var trimmed = (displayName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Display name cannot be whitespace.", nameof(displayName));
        }

        // Presentation boundary → domain VOs: reject oversize bios and non-PNG avatars
        // before the publish workflow ever sees them.
        var bioResult = StatusBio.CreateOptional(statusBio);
        if (bioResult.IsFailure)
        {
            throw new InvalidOperationException(bioResult.Error!.Description);
        }

        AvatarPng? avatar = null;
        if (avatarPng is not null)
        {
            var avatarResult = AvatarPng.Create(avatarPng);
            if (avatarResult.IsFailure)
            {
                throw new InvalidOperationException(avatarResult.Error!.Description);
            }

            avatar = avatarResult.Value;
        }

        using var scope = _scopeFactory.CreateScope();
        var profileSyncWorkflow = scope.ServiceProvider.GetRequiredService<IProfileSyncWorkflow>();
        var publishRes = await profileSyncWorkflow.PublishOwnProfileAsync(
            new PublishOwnProfileCommand(
                identityId,
                trimmed,
                UpdateStatusBio: true,
                StatusBio: bioResult.Value,
                UpdateAvatar: true,
                Avatar: avatar,
                AdvanceRevision: true),
            ct).ConfigureAwait(false);
        if (publishRes.IsFailure)
        {
            throw new InvalidOperationException(publishRes.Error!.Description);
        }
    }

    public Task ShredAndDeleteAsync(
        PublicIdentityId identityId,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => ShredAndDeleteCoreAsync(identityId, t), ct);

    private async Task ShredAndDeleteCoreAsync(
        PublicIdentityId identityId,
        CancellationToken ct)
    {
        var result = await _personaDeletionWorkflow
            .DeletePersonaAsync(identityId, deleteRemoteRelayAccounts: true, ct)
            .ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error.Description);
        }
    }

    private PersonaDirectoryEntry ToEntry(
        IdentityProfile profile,
        IReadOnlyDictionary<PublicIdentityId, IdentityLaunchSettings> settings)
    {
        var entity = settings.TryGetValue(profile.Id, out var s) ? s : null;
        return new PersonaDirectoryEntry(
            profile.Id,
            profile.DisplayName,
            entity?.AutoStart ?? false,
            entity?.SidebarOrder ?? int.MaxValue,
            profile.StatusBio?.Value,
            profile.AvatarPng?.ToArray());
    }
}
