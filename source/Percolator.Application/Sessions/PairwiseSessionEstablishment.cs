using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Sessions;

/// <summary>
/// On-demand pairwise session establishment for group co-members (session-flow §8.1):
/// no contact-approval ceremony is required between members of the same group. Shared by
/// the group-key distribution and group lifecycle services so the session-check → bundle-fetch
/// → handshake sequence exists exactly once.
/// </summary>
public static class PairwiseSessionEstablishment
{
    public static async Task<DomainResult> EnsureSessionAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId,
        IRatchetSessionRepository ratchetSessionRepo,
        IPreKeyBundleProvider preKeyBundleProvider,
        IHandshakeInitiator handshakeInitiator,
        CancellationToken ct)
    {
        var hasSession = await ratchetSessionRepo.HasActiveSessionAsync(ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId, ct).ConfigureAwait(false);
        if (hasSession)
        {
            return DomainResult.Success();
        }

        var bundleResult = await preKeyBundleProvider.FetchConsumableBundleAsync(
            ownerId, remotePeerId, remoteDeviceId, relayEndpoint, ct).ConfigureAwait(false);
        if (bundleResult.IsFailure)
        {
            return DomainResult.Failure(bundleResult.Error);
        }

        if (bundleResult.Value is not { } bundle)
        {
            return DomainResult.Failure(new DomainError(
                "NULL_PREKEY_BUNDLE", "Relay returned no pre-key bundle for the requested device."));
        }

        if (bundle.DeviceId != remoteDeviceId)
        {
            return DomainResult.Failure(new DomainError(
                "PREKEY_DEVICE_MISMATCH", "Relay returned a pre-key bundle for a different device than requested."));
        }

        var handshakeResult = await handshakeInitiator.InitiateHandshakeAsync(
            ownerId,
            ownerDeviceId,
            remotePeerId,
            relayEndpoint,
            relayIdentityId,
            bundle,
            ct: ct).ConfigureAwait(false);

        return handshakeResult.IsFailure ? DomainResult.Failure(handshakeResult.Error) : DomainResult.Success();
    }

    /// <summary>
    /// Establishes a pairwise session when the peer's device set is not yet known. A null
    /// device selector asks the relay for the account's default active device bundle; the
    /// returned bundle is authoritative for the actual device and registration id.
    /// </summary>
    public static async Task<DomainResult<DeviceId>> EnsureSessionForUnknownDeviceAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId,
        IRatchetSessionRepository ratchetSessionRepo,
        IPreKeyBundleProvider preKeyBundleProvider,
        IHandshakeInitiator handshakeInitiator,
        IPeerDeviceRegistrationStore deviceRegistrationStore,
        IPeerContactRepository peerContactRepo,
        IPeerIdentityKeyPinStore identityKeyPinStore,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(peerContactRepo);
        ArgumentNullException.ThrowIfNull(identityKeyPinStore);
        ArgumentNullException.ThrowIfNull(cryptoEngine);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var bundleResult = await preKeyBundleProvider.FetchConsumableBundleAsync(
            ownerId, remotePeerId, deviceId: null, relayEndpoint, ct).ConfigureAwait(false);
        if (bundleResult.IsFailure)
        {
            return DomainResult<DeviceId>.Failure(bundleResult.Error!);
        }

        if (bundleResult.Value is not { } bundle)
        {
            return DomainResult<DeviceId>.Failure(new DomainError(
                "NULL_PREKEY_BUNDLE", "Relay returned no pre-key bundle for the default active device."));
        }

        if (!bundle.DeviceId.IsValid)
        {
            return DomainResult<DeviceId>.Failure(new DomainError(
                "INVALID_REMOTE_DEVICE_ID", "Relay returned a default-device bundle without a concrete non-zero device id."));
        }

        var hasSession = await ratchetSessionRepo.HasActiveSessionAsync(ownerId, ownerDeviceId, remotePeerId, bundle.DeviceId, relayIdentityId, ct).ConfigureAwait(false);
        if (hasSession)
        {
            var contact = await peerContactRepo.GetByPeerIdAsync(ownerId, remotePeerId, ct).ConfigureAwait(false);
            if (contact?.PrimaryPublicKey != null && !bundle.IdentityKey.Equals(contact.PrimaryPublicKey))
            {
                return DomainResult<DeviceId>.Failure(new DomainError(
                    "IDENTITY_KEY_MISMATCH",
                    "Remote pre-key bundle identity key does not match the pinned contact identity key."));
            }

            var spkValid = cryptoEngine.VerifyEd25519Signature(
                bundle.IdentityKey,
                bundle.SignedPreKey.Span,
                bundle.SignedPreKeySignature.Span);
            var pqspkValid = cryptoEngine.VerifyEd25519Signature(
                bundle.IdentityKey,
                bundle.PqPreKeyPublic.Span,
                bundle.PqPreKeySignature.Span);
            if (!spkValid || !pqspkValid)
            {
                return DomainResult<DeviceId>.Failure(new DomainError(
                    "INVALID_PREKEY_SIGNATURE",
                    "Remote pre-key bundle failed SPK or PQSPK signature verification."));
            }

            await deviceRegistrationStore.UpsertAsync(
                ownerId,
                remotePeerId,
                relayIdentityId,
                bundle.DeviceId,
                bundle.RegistrationId,
                ct).ConfigureAwait(false);
            var pinOutcome = await identityKeyPinStore.VerifyOrPinAsync(
                ownerId,
                remotePeerId,
                bundle.IdentityKey,
                timeProvider.UtcNow,
                IdentityTrustDirection.Sending,
                ct).ConfigureAwait(false);
            if (pinOutcome == IdentityPinOutcome.KeyMismatch)
            {
                return DomainResult<DeviceId>.Failure(new DomainError(
                    "IDENTITY_KEY_MISMATCH",
                    "Remote pre-key bundle identity key does not match pinned identity key."));
            }
            return DomainResult<DeviceId>.Success(bundle.DeviceId);
        }

        var handshakeResult = await handshakeInitiator.InitiateHandshakeAsync(
            ownerId,
            ownerDeviceId,
            remotePeerId,
            relayEndpoint,
            relayIdentityId,
            bundle,
            ct: ct).ConfigureAwait(false);

        return handshakeResult.IsFailure
            ? DomainResult<DeviceId>.Failure(handshakeResult.Error!)
            : DomainResult<DeviceId>.Success(bundle.DeviceId);
    }

    /// <summary>
    /// Resolves recipient devices explicitly known on the peer's contact record. Unknown
    /// device sets return empty; callers use relay-selected bootstrap for that case.
    /// </summary>
    public static async Task<IReadOnlyList<DeviceId>> ResolveRecipientDevicesAsync(
        IPeerContactRepository peerContactRepository,
        PublicIdentityId ownerId,
        PublicIdentityId remotePeerId,
        CancellationToken ct)
    {
        var contact = await peerContactRepository.GetByPeerIdAsync(ownerId, remotePeerId, ct).ConfigureAwait(false);
        return contact?.RegisteredDevices.ToArray() ?? Array.Empty<DeviceId>();
    }

    /// <summary>
    /// Resolves recipient devices using relay-reconciled registration state first, then the
    /// contact record. The registration store takes precedence because mismatch healing is
    /// authoritative for the peer's current device set.
    /// </summary>
    public static async Task<IReadOnlyList<DeviceId>> ResolveRecipientDevicesAsync(
        IPeerContactRepository peerContactRepository,
        IPeerDeviceRegistrationStore deviceRegistrationStore,
        PublicIdentityId ownerId,
        PublicIdentityId remotePeerId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct)
    {
        var stored = await deviceRegistrationStore.GetDeviceMapAsync(ownerId, remotePeerId, relayIdentityId, ct).ConfigureAwait(false);
        if (stored.Count > 0)
        {
            return stored.Keys.OrderBy(device => device.Value).ToArray();
        }

        return await ResolveRecipientDevicesAsync(peerContactRepository, ownerId, remotePeerId, ct).ConfigureAwait(false);
    }
}

