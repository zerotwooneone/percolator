using System.Security.Cryptography;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.PluginSdk.Events;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Delivery;

/// <summary>
/// Driving service behind the Desktop "Exchanges" surface: manages <see cref="RelayRegistration"/>
/// aggregates (local relay hosts and remote relays) and coordinates mailbox provisioning through
/// <see cref="IRelayMailboxProvisioner"/>. Mailbox bindings are per (owner identity, device).
/// </summary>
public sealed class RelayDirectoryService : IRelayDirectory
{
    /// <summary>
    /// A provisioned mark newer than this window counts as still-provisioned; older
    /// marks trigger one re-provisioning RPC (24h rotation).
    /// </summary>
    private static readonly TimeSpan ProvisioningFreshnessWindow = TimeSpan.FromHours(24);

    private readonly IRelayRegistrationRepository _relayRepository;
    private readonly IIdentityProfileRepository _profileRepository;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly IPrivatePreKeyStore _preKeyStore;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IRelayMailboxProvisioner _provisioner;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILocalDeviceContext _localDeviceContext;

    public RelayDirectoryService(
        IRelayRegistrationRepository relayRepository,
        IIdentityProfileRepository profileRepository,
        ILocalIdentityKeyStore identityKeyStore,
        IPrivatePreKeyStore preKeyStore,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        IRelayMailboxProvisioner provisioner,
        IEventPublisher eventPublisher,
        ILocalDeviceContext localDeviceContext)
    {
        _relayRepository = relayRepository;
        _profileRepository = profileRepository;
        _identityKeyStore = identityKeyStore;
        _preKeyStore = preKeyStore;
        _cryptoEngine = cryptoEngine;
        _timeProvider = timeProvider;
        _provisioner = provisioner;
        _eventPublisher = eventPublisher;
        _localDeviceContext = localDeviceContext;
    }

    public async Task<IReadOnlyList<RelayDirectoryEntry>> ListAsync(CancellationToken ct = default)
    {
        var registrations = await _relayRepository.GetAllAsync(ct).ConfigureAwait(false);
        var profiles = await _profileRepository.GetAllAsync(ct).ConfigureAwait(false);
        var relayProfiles = profiles
            .Where(p => p.Role == IdentityRole.RelayHost)
            .ToDictionary(p => p.Id);

        var entries = new List<RelayDirectoryEntry>(registrations.Count);
        foreach (var registration in registrations)
        {
            var isLocal = relayProfiles.TryGetValue(registration.Id, out var profile);
            entries.Add(new RelayDirectoryEntry(
                registration.Id,
                isLocal ? profile!.DisplayName : registration.Endpoint.Value,
                registration.Endpoint,
                isLocal,
                registration.Bindings.Select(b => b.OwnerIdentityId).Distinct().ToList(),
                registration.Bindings.Where(b => b.Status == RelayBindingStatus.Active).Select(b => b.OwnerIdentityId).Distinct().ToList(),
                registration.RelaySigningPublicKey));
        }


        return entries;
    }

    public async Task<DomainResult<RelayDirectoryEntry>> CreateLocalRelayHostAsync(
        string displayName,
        RelayEndpoint endpoint,
        IEnumerable<PublicIdentityId> initialLinkedOwnerIds,
        CancellationToken ct = default)
    {
        // The relay's Ed25519 signing keypair is generated first so the canonical
        // RelayIdentityId is derived from it (not the caller-supplied UI preview id).
        var (priv, pub) = _cryptoEngine.GenerateEphemeralKeyPair();
        var relayPubKey = IdentityKey.FromSpan(pub.Span);
        var derivedRelayId = RelayRegistration.DeriveRelayIdentityId(relayPubKey);

        var profileResult = IdentityProfile.Create(derivedRelayId, displayName, IdentityRole.RelayHost, _timeProvider);
        if (profileResult.IsFailure)
        {
            return DomainResult<RelayDirectoryEntry>.Failure(profileResult.Error);
        }

        using var profileKey = ProfileKey.Generate();
        try
        {
            await _identityKeyStore
                .SaveIdentityKeysAsync(derivedRelayId, priv, relayPubKey, profileKey, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            priv.Zeroize();
        }

        await _profileRepository.SaveAsync(profileResult.Value!, ct).ConfigureAwait(false);

        var registrationResult = RelayRegistration.Create(derivedRelayId, endpoint, null, _timeProvider, relayPubKey);
        if (registrationResult.IsFailure)
        {
            return DomainResult<RelayDirectoryEntry>.Failure(registrationResult.Error);
        }

        var registration = registrationResult.Value!;
        var linkedOwners = new List<PublicIdentityId>();
        foreach (var ownerId in initialLinkedOwnerIds)
        {
            var linkResult = registration.LinkIdentity(ownerId, _localDeviceContext.LocalDeviceId, _timeProvider);
            if (linkResult.IsFailure)
            {
                return DomainResult<RelayDirectoryEntry>.Failure(linkResult.Error);
            }

            // Dedup: a repeated owner id must not produce a second event/entry.
            if (!linkedOwners.Contains(ownerId))
            {
                linkedOwners.Add(ownerId);
            }
        }

        await _relayRepository.SaveAsync(registration, ct).ConfigureAwait(false);
        foreach (var ownerId in linkedOwners)
        {
            await _eventPublisher.PublishAsync(
                new MailboxBindingChangedEvent(ownerId, derivedRelayId, MailboxBindingChangeKind.Linked),
                ct).ConfigureAwait(false);
        }

        return DomainResult<RelayDirectoryEntry>.Success(new RelayDirectoryEntry(
            derivedRelayId,
            profileResult.Value!.DisplayName,
            endpoint,
            IsLocalRelayHost: true,
            linkedOwners,
            RelaySigningPublicKey: relayPubKey));
    }

    public async Task<DomainResult<RelayDirectoryEntry>> RegisterRemoteRelayAsync(
        RelayEndpoint endpoint,
        IdentityKey relaySigningPublicKey,
        CertificatePin? pinnedCertificate = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relaySigningPublicKey);

        var canonicalId = RelayRegistration.DeriveRelayIdentityId(relaySigningPublicKey);
        var existing = await _relayRepository.GetByIdAsync(canonicalId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            // Idempotent re-registration: the canonical id binds to the key, so a
            // mismatching stored key is fail-closed corruption, not a key rotation.
            if (!CryptographicOperations.FixedTimeEquals(existing.RelaySigningPublicKey.Span, relaySigningPublicKey.Span))
            {
                return DomainResult<RelayDirectoryEntry>.Failure(
                    new DomainError("RELAY_SIGNING_KEY_CHANGED", "Pinned relay signing public key cannot be changed."));
            }

            var updateResult = existing.UpdateEndpoint(endpoint);
            if (updateResult.IsFailure)
            {
                return DomainResult<RelayDirectoryEntry>.Failure(updateResult.Error);
            }

            await _relayRepository.SaveAsync(existing, ct).ConfigureAwait(false);

            var existingProfile = await _profileRepository.GetByIdAsync(canonicalId, ct).ConfigureAwait(false);
            var existingIsLocal = existingProfile?.Role == IdentityRole.RelayHost;
            return DomainResult<RelayDirectoryEntry>.Success(new RelayDirectoryEntry(
                canonicalId,
                existingIsLocal ? existingProfile!.DisplayName : endpoint.Value,
                endpoint,
                IsLocalRelayHost: existingIsLocal,
                existing.Bindings.Select(b => b.OwnerIdentityId).Distinct().ToList(),
                existing.Bindings.Where(b => b.Status == RelayBindingStatus.Active).Select(b => b.OwnerIdentityId).Distinct().ToList(),
                existing.RelaySigningPublicKey));
        }

        var registrationResult = RelayRegistration.Create(canonicalId, endpoint, pinnedCertificate, _timeProvider, relaySigningPublicKey);
        if (registrationResult.IsFailure)
        {
            return DomainResult<RelayDirectoryEntry>.Failure(registrationResult.Error);
        }

        var registration = registrationResult.Value!;
        await _relayRepository.SaveAsync(registration, ct).ConfigureAwait(false);

        return DomainResult<RelayDirectoryEntry>.Success(new RelayDirectoryEntry(
            canonicalId,
            endpoint.Value,
            endpoint,
            IsLocalRelayHost: false,
            new List<PublicIdentityId>(),
            RelaySigningPublicKey: relaySigningPublicKey));
    }

    public async Task<DomainResult> UpdateLocalRelayHostEndpointAsync(
        PublicIdentityId relayIdentityId,
        RelayEndpoint endpoint,
        CancellationToken ct = default)
    {
        var registration = await _relayRepository.GetByIdAsync(relayIdentityId, ct).ConfigureAwait(false);
        if (registration is null)
        {
            return DomainResult.Failure(
                new DomainError("RELAY_NOT_FOUND", "No relay registration exists for the given relay identity."));
        }

        var profile = await _profileRepository.GetByIdAsync(relayIdentityId, ct).ConfigureAwait(false);
        if (profile?.Role != IdentityRole.RelayHost)
        {
            return DomainResult.Failure(new DomainError(
                "RELAY_NOT_SELF_HOSTED", "Only a local relay host may rebind its stored endpoint."));
        }

        var updateResult = registration.UpdateEndpoint(endpoint);
        if (updateResult.IsFailure)
        {
            return updateResult;
        }

        await _relayRepository.SaveAsync(registration, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async Task<DomainResult<RelayMailboxBinding>> LinkIdentityAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        DrainToken? drainToken = null,
        CancellationToken ct = default)
    {
        var registration = await _relayRepository.GetByIdAsync(relayIdentityId, ct).ConfigureAwait(false);
        if (registration is null)
        {
            return DomainResult<RelayMailboxBinding>.Failure(
                new DomainError("RELAY_NOT_FOUND", "No relay registration exists for the given relay identity."));
        }

        var wasLinked = registration.Bindings.Any(b => b.OwnerIdentityId == ownerIdentityId && b.DeviceId == deviceId);
        var linkResult = registration.LinkIdentity(ownerIdentityId, deviceId, _timeProvider, drainToken);
        if (linkResult.IsFailure)
        {
            return linkResult;
        }

        if (!wasLinked)
        {
            await _relayRepository.SaveAsync(registration, ct).ConfigureAwait(false);
            await _eventPublisher.PublishAsync(
                new MailboxBindingChangedEvent(ownerIdentityId, relayIdentityId, MailboxBindingChangeKind.Linked),
                ct).ConfigureAwait(false);
        }
        return linkResult;
    }

    public async Task<DomainResult> UnlinkIdentityAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        var registration = await _relayRepository.GetByIdAsync(relayIdentityId, ct).ConfigureAwait(false);
        if (registration is null)
        {
            return DomainResult.Failure(
                new DomainError("RELAY_NOT_FOUND", "No relay registration exists for the given relay identity."));
        }

        var wasLinked = registration.Bindings.Any(b => b.OwnerIdentityId == ownerIdentityId && b.DeviceId == deviceId);
        var unlinkResult = registration.UnlinkIdentity(ownerIdentityId, deviceId);
        if (unlinkResult.IsFailure)
        {
            return unlinkResult;
        }

        // UnlinkIdentity is a documented no-op for absent bindings — emit the
        // event (and the write) only when a binding was actually removed.
        if (wasLinked)
        {
            await _relayRepository.SaveAsync(registration, ct).ConfigureAwait(false);
            await _eventPublisher.PublishAsync(
                new MailboxBindingChangedEvent(ownerIdentityId, relayIdentityId, MailboxBindingChangeKind.Unlinked),
                ct).ConfigureAwait(false);
        }
        return DomainResult.Success();
    }

    public async Task<DomainResult> SetMailboxBindingStatusAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        RelayBindingStatus status,
        CancellationToken ct = default)
    {
        var registration = await _relayRepository.GetByIdAsync(relayIdentityId, ct).ConfigureAwait(false);
        if (registration is null)
        {
            return DomainResult.Failure(
                new DomainError("RELAY_NOT_FOUND", "No relay registration exists for the given relay identity."));
        }

        var result = registration.SetBindingStatus(ownerIdentityId, deviceId, status);
        if (result.IsFailure)
        {
            return result;
        }

        await _relayRepository.SaveAsync(registration, ct).ConfigureAwait(false);
        await _eventPublisher.PublishAsync(
            new MailboxBindingChangedEvent(
                ownerIdentityId,
                relayIdentityId,
                status == RelayBindingStatus.Active ? MailboxBindingChangeKind.Linked : MailboxBindingChangeKind.Unlinked),
            ct).ConfigureAwait(false);

        return DomainResult.Success();
    }


    public async Task<DomainResult> EnsureMailboxProvisionedAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        var registration = await _relayRepository.GetByIdAsync(relayIdentityId, ct).ConfigureAwait(false);
        if (registration is null)
        {
            // Absent registration is a wiring error, not a first-connect case — the
            // provisioning RPC does not create the registration row.
            return DomainResult.Failure(
                new DomainError("RELAY_NOT_FOUND", "No relay registration exists for the given relay identity."));
        }

        var binding = registration.Bindings.FirstOrDefault(b => b.OwnerIdentityId == ownerIdentityId && b.DeviceId == deviceId);
        if (binding is null)
        {
            return DomainResult.Failure(
                new DomainError("MAILBOX_BINDING_NOT_FOUND", "Owner identity device is not linked to the given relay."));
        }

        var now = _timeProvider.UtcNow;
        if (binding.MailboxProvisionedUtc is { } provisionedUtc &&
            now - provisionedUtc < ProvisioningFreshnessWindow)
        {
            return DomainResult.Success();
        }

        var tokensResult = await GetMailboxTokensAsync(ownerIdentityId, deviceId, relayIdentityId, ct).ConfigureAwait(false);
        if (tokensResult.IsFailure)
        {
            return DomainResult.Failure(tokensResult.Error);
        }

        var provisionResult = await _provisioner
            .ProvisionMailboxAsync(ownerIdentityId, relayIdentityId, registration.Endpoint, tokensResult.Value!, ct)
            .ConfigureAwait(false);
        if (provisionResult.IsFailure)
        {
            return DomainResult.Failure(provisionResult.Error);
        }

        // Pending approval is recoverable: do NOT stamp MailboxProvisionedUtc —
        // the freshness window would suppress the retry that re-drives
        // RegisterMailbox after operator approval.
        if (provisionResult.Value == MailboxProvisioningStatus.PendingApproval)
        {
            return DomainResult.Failure(new DomainError(
                "RELAY_REGISTRATION_PENDING_APPROVAL",
                "Mailbox registration is pending relay-operator approval; retry after approval."));
        }

        var markResult = registration.MarkMailboxProvisioned(ownerIdentityId, deviceId, _timeProvider);
        if (markResult.IsFailure)
        {
            return markResult;
        }

        await _relayRepository.SaveAsync(registration, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async Task<DomainResult<MailboxTokenTriad>> GetMailboxTokensAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        var publicKey = await _identityKeyStore.GetIdentityPublicKeyAsync(ownerIdentityId, ct).ConfigureAwait(false);
        if (publicKey is null)
        {
            return DomainResult<MailboxTokenTriad>.Failure(
                new DomainError("IDENTITY_KEYS_MISSING", "No identity keys stored for the given owner identity."));
        }

        var profileKey = await _identityKeyStore.GetProfileKeyAsync(ownerIdentityId, ct).ConfigureAwait(false);
        if (profileKey is null)
        {
            // Pre-Phase-2 vault row: mint a profile key explicitly. Rotation is safe here because
            // no DeliveryToken was ever derivable without it.
            profileKey = await _identityKeyStore.RotateProfileKeyAsync(ownerIdentityId, ct).ConfigureAwait(false);
        }

        var registration = await _relayRepository.GetByIdAsync(relayIdentityId, ct).ConfigureAwait(false);
        var binding = registration?.Bindings.FirstOrDefault(b => b.OwnerIdentityId == ownerIdentityId && b.DeviceId == deviceId);
        if (binding is null)
        {
            return DomainResult<MailboxTokenTriad>.Failure(
                new DomainError("MAILBOX_BINDING_NOT_FOUND", "Owner identity device is not linked to the given relay."));
        }

        var delivery = DeliveryToken.DeriveFromProfileKey(profileKey);
        return DomainResult<MailboxTokenTriad>.Success(new MailboxTokenTriad(
            ownerIdentityId,
            deviceId,
            delivery,
            binding.DrainToken,
            binding.RegistrationId));
    }

    public async Task<DomainResult> ProvisionLinkedMailboxesAsync(
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default)
    {
        var registrations = await _relayRepository.GetByOwnerIdentityAsync(ownerIdentityId, ct).ConfigureAwait(false);
        var localDeviceId = _localDeviceContext.LocalDeviceId;
        foreach (var registration in registrations)
        {
            var binding = registration.Bindings.FirstOrDefault(b => b.OwnerIdentityId == ownerIdentityId && b.DeviceId == localDeviceId);
            if (binding is null || binding.Status != RelayBindingStatus.Active)
            {
                continue;
            }

            var tokensResult = await GetMailboxTokensAsync(ownerIdentityId, localDeviceId, registration.Id, ct).ConfigureAwait(false);
            if (tokensResult.IsFailure)
            {
                return DomainResult.Failure(tokensResult.Error);
            }

            var tokens = tokensResult.Value!;

            var provisionResult = await _provisioner
                .ProvisionMailboxAsync(ownerIdentityId, registration.Id, registration.Endpoint, tokens, ct)
                .ConfigureAwait(false);
            if (provisionResult.IsFailure)
            {
                return DomainResult.Failure(provisionResult.Error);
            }

            // Pending approval: no credentials bound yet — skip the publish for
            // this binding without aborting the remaining registrations.
            if (provisionResult.Value == MailboxProvisioningStatus.PendingApproval)
            {
                continue;
            }

            var publishResult = await _provisioner
                .PublishPreKeyBundleAsync(ownerIdentityId, localDeviceId, registration.Endpoint, tokens, 100u, 100u, ct: ct)
                .ConfigureAwait(false);
            if (publishResult.IsFailure)
            {
                return DomainResult.Failure(publishResult.Error);
            }
        }

        return DomainResult.Success();
    }
}
