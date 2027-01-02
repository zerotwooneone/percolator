using System.Security.Cryptography;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Routing;
using Percolator.Application.Security;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Handshake;

/// <summary>
/// Outbound (initiator) side of the pairwise X3DH handshake: key agreement, initial 0-RTT
/// payload encryption, session persistence, and handshake outbox enqueue. Carries zero
/// <see cref="IAppRouter"/> dependency — inbound payload dispatch is responder-only.
/// </summary>
public sealed class HandshakeInitiator : IHandshakeInitiator
{
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly IRatchetSessionRepository _sessionRepo;
    private readonly IOutboxRepository _outboxRepo;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IEventPublisher _eventPublisher;
    private readonly ISessionWirePacker _wirePacker;
    private readonly IRoutingCoordinator _routingCoordinator;
    private readonly IPeerDeviceRegistrationStore _deviceRegistrationStore;
    private readonly IPeerContactRepository _contactRepo;
    private readonly IChannelLockService _channelLockService;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IPeerIdentityKeyPinStore _identityKeyPinStore;

    public HandshakeInitiator(
        ILocalIdentityKeyStore identityKeyStore,
        IRatchetSessionRepository sessionRepo,
        IOutboxRepository outboxRepo,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        IEventPublisher eventPublisher,
        ISessionWirePacker wirePacker,
        IRoutingCoordinator routingCoordinator,
        IPeerDeviceRegistrationStore deviceRegistrationStore,
        IPeerContactRepository contactRepo,
        IChannelLockService channelLockService,
        IRelayDirectory relayDirectory,
        IPeerIdentityKeyPinStore identityKeyPinStore)
    {
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _sessionRepo = sessionRepo ?? throw new ArgumentNullException(nameof(sessionRepo));
        _outboxRepo = outboxRepo ?? throw new ArgumentNullException(nameof(outboxRepo));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _wirePacker = wirePacker ?? throw new ArgumentNullException(nameof(wirePacker));
        _routingCoordinator = routingCoordinator ?? throw new ArgumentNullException(nameof(routingCoordinator));
        _deviceRegistrationStore = deviceRegistrationStore ?? throw new ArgumentNullException(nameof(deviceRegistrationStore));
        ArgumentNullException.ThrowIfNull(contactRepo);
        _contactRepo = contactRepo;
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _identityKeyPinStore = identityKeyPinStore ?? throw new ArgumentNullException(nameof(identityKeyPinStore));
    }

    public async ValueTask<DomainResult<DirectRatchetSession>> InitiateHandshakeAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId,
        PreKeyBundle remoteBundle,
        AppId? initialAppId = null,
        ReadOnlyMemory<byte>? initialPayload = null,
        ChannelId? groupChannelId = null,
        CancellationToken ct = default)
    {
        if (remoteBundle == null)
        {
            return DomainResult<DirectRatchetSession>.Failure(
                new DomainError("NULL_PREKEY_BUNDLE", "Remote pre-key bundle cannot be null."));
        }
        if (relayEndpoint == null)
        {
            return DomainResult<DirectRatchetSession>.Failure(
                new DomainError("MISSING_RELAY_ENDPOINT", "RelayEndpoint cannot be null."));
        }
        if (!relayIdentityId.IsValid)
        {
            return DomainResult<DirectRatchetSession>.Failure(
                new DomainError("MISSING_RELAY_IDENTITY", "RelayIdentityId must be valid."));
        }
        if (!remoteBundle.DeviceId.IsValid)
        {
            return DomainResult<DirectRatchetSession>.Failure(
                new DomainError("INVALID_REMOTE_DEVICE_ID", "Remote pre-key bundle must identify a concrete non-zero device."));
        }

        var contact = await _contactRepo.GetByPeerIdAsync(ownerId, remotePeerId, ct).ConfigureAwait(false);
        if (contact?.PrimaryPublicKey != null && !remoteBundle.IdentityKey.Equals(contact.PrimaryPublicKey))
        {
            return DomainResult<DirectRatchetSession>.Failure(new DomainError(
                "IDENTITY_KEY_MISMATCH",
                "Remote pre-key bundle identity key does not match the pinned contact identity key."));
        }

        using var identityPrivateKey = await _identityKeyStore.GetIdentityPrivateKeyAsync(ownerId, ct);
        if (identityPrivateKey == null)
        {
            return DomainResult<DirectRatchetSession>.Failure(
                new DomainError("IDENTITY_KEY_NOT_FOUND", "Local identity private key is missing."));
        }

        var ownerPublicKey = await _identityKeyStore.GetIdentityPublicKeyAsync(ownerId, ct);
        if (ownerPublicKey == null)
        {
            return DomainResult<DirectRatchetSession>.Failure(
                new DomainError("IDENTITY_KEY_NOT_FOUND", "Local identity public key is missing."));
        }

        var x3dhResult = X3dhAgreement.Initiate(identityPrivateKey.Span, ownerPublicKey, remoteBundle, _cryptoEngine);
        if (!x3dhResult.IsSuccess)
        {
            return DomainResult<DirectRatchetSession>.Failure(x3dhResult.Error!);
        }

        var initiatorResult = x3dhResult.Value!;
        var sessionResult = DirectRatchetSession.CreateFromX3dhInitiator(
            ownerId,
            ownerDeviceId,
            remotePeerId,
            remoteBundle.DeviceId,
            initiatorResult,
            remoteBundle.SignedPreKey,
            remoteBundle.IdentityKey,
            _cryptoEngine);

        if (!sessionResult.IsSuccess)
        {
            return sessionResult;
        }

        var session = sessionResult.Value!;

        var tokensResult = await _relayDirectory.GetMailboxTokensAsync(ownerId, ownerDeviceId, relayIdentityId, ct).ConfigureAwait(false);
        if (tokensResult.IsFailure || tokensResult.Value == null)
        {
            return DomainResult<DirectRatchetSession>.Failure(new DomainError(
                "MAILBOX_TOKENS_MISSING",
                "Cannot send a PreKey handshake without the local device's mailbox token triad for the relay."));
        }

        // Every initiation carries an inner AEAD payload — a greeting-less PreKey message
        // leaves the responder nothing to verify (X3DH alone proves no eph_priv possession),
        // so callers that don't supply a greeting get a no-op control frame instead.
        var greetingAppId = initialAppId ?? AppId.SessionGreeting;
        var greetingPayload = initialPayload ?? ReadOnlyMemory<byte>.Empty;

        var stepResult = session.StepSendingChain(_cryptoEngine);
        if (!stepResult.IsSuccess)
        {
            return DomainResult<DirectRatchetSession>.Failure(stepResult.Error!);
        }

        var (counter, messageKey, localEphemeralKey) = stepResult.Value;
        var inner = new byte[1 + greetingPayload.Length];
        inner[0] = greetingAppId.Value;
        greetingPayload.Span.CopyTo(inner.AsSpan(1));

        var padded = PayloadPadding.ApplyPadding(inner);
        var ratchetHeader = new RatchetHeader(
            localEphemeralKey ?? session.LocalEphemeralPublicKey!,
            counter,
            session.PreviousSendingChainLength);
        byte[] encryptedInitialPayload;
        try
        {
            using (messageKey)
            using (var expanded = messageKey.Expand(counter))
            {
                var aeadCiphertext = _cryptoEngine.EncryptAesGcm(
                    expanded.CipherKey,
                    expanded.Nonce,
                    padded,
                    DirectRatchetSession.BuildCanonicalAssociatedData(ownerPublicKey, remoteBundle.IdentityKey, ratchetHeader));
                encryptedInitialPayload = _wirePacker.PackDirectRatchetMessage(ratchetHeader, aeadCiphertext).ToArray();
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inner);
            CryptographicOperations.ZeroMemory(padded);
        }

        // Assemble handshake outbox package
        uint? oneTimePreKeyId = remoteBundle.OneTimePreKey != null ? remoteBundle.OneTimePreKeyId : null;

        var pending = new UnacknowledgedPreKeyState(
            ownerPublicKey,
            initiatorResult.EphemeralPublicKey,
            remoteBundle.SignedPreKeyId,
            oneTimePreKeyId,
            remoteBundle.PqPreKeyId,
            initiatorResult.PqKemCiphertext,
            _timeProvider.UtcNow,
            tokensResult.Value.RegistrationId);

        // Pin the remote identity key before installing the session — a KeyMismatch must
        // abort the initiation with zero committed state (no session, no outbox job).
        var pinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
            ownerId,
            remotePeerId,
            remoteBundle.IdentityKey,
            _timeProvider.UtcNow,
            IdentityTrustDirection.Sending,
            ct).ConfigureAwait(false);
        if (pinOutcome == IdentityPinOutcome.KeyMismatch)
        {
            return DomainResult<DirectRatchetSession>.Failure(new DomainError(
                "IDENTITY_KEY_MISMATCH", "Remote pre-key bundle identity key does not match pinned identity key."));
        }

        var pairwiseLockId = ChannelId.DeterministicForDirect(ownerId, remotePeerId, relayIdentityId);
        using (await _channelLockService.AcquireLockAsync(pairwiseLockId, ct).ConfigureAwait(false))
        {
            // Re-validate consent inside the gate: peer deletion holds this same lock while
            // tearing down state, so a contact observed above can be gone already.
            if (contact != null)
            {
                var currentContact = await _contactRepo.GetByPeerIdAsync(ownerId, remotePeerId, ct).ConfigureAwait(false);
                if (currentContact == null ||
                    currentContact.TrustLevel == PeerTrustLevel.Blocked ||
                    currentContact.State is ContactState.PendingApproval or ContactState.Rejected)
                {
                    return DomainResult<DirectRatchetSession>.Failure(new DomainError(
                        DomainErrorCodes.ContactTeardown,
                        "Contact was deleted or restaged before initiation committed."));
                }
            }

            var record = await _sessionRepo.GetRecordAsync(
                    ownerId, ownerDeviceId, remotePeerId, remoteBundle.DeviceId, relayIdentityId, ct).ConfigureAwait(false)
                ?? new DirectRatchetSessionRecord(ownerId, ownerDeviceId, remotePeerId, remoteBundle.DeviceId, relayIdentityId);
            session.SetPendingPreKey(pending);
            record.InstallLocalInitiation(session);
            await _sessionRepo.SaveRecordAsync(record, ct).ConfigureAwait(false);
        }

        var packed = _wirePacker.PackHandshakeMessage(pending.ToHandshakeHeader(), encryptedInitialPayload);
        var handshakePackage = packed.ToArray();

        var channelId = groupChannelId.HasValue && groupChannelId.Value.IsValid
            ? groupChannelId.Value
            : ChannelId.DeterministicForDirect(ownerId, remotePeerId, relayIdentityId);
        var routeResult = await _routingCoordinator.ResolveRouteAsync(ownerId, remotePeerId, relayIdentityId, ct).ConfigureAwait(false);
        var deliveryToken = routeResult.IsSuccess
            ? routeResult.Value.TargetDeliveryToken
            : null;

        var route = new Delivery.DeliveryRoute(
            DeliveryRouteType.RelayedOneToOne,
            remotePeerId,
            relayEndpoint,
            relayIdentityId,
            deliveryToken);

        var jobResult = OutboxJob.Create(
            channelId,
            ownerId,
            ownerDeviceId,
            remotePeerId,
            remoteBundle.DeviceId,
            route,
            handshakePackage,
            _timeProvider);

        if (jobResult.IsFailure)
        {
            return DomainResult<DirectRatchetSession>.Failure(jobResult.Error!);
        }

        await _outboxRepo.SaveAsync(jobResult.Value!, ct);
        await _deviceRegistrationStore.UpsertAsync(
            ownerId,
            remotePeerId,
            relayIdentityId,
            remoteBundle.DeviceId,
            remoteBundle.RegistrationId,
            ct).ConfigureAwait(false);
        await _eventPublisher.PublishAsync(
            new OutboxJobEnqueuedEvent(jobResult.Value!.Id, ownerId, _timeProvider.UtcNow), ct);

        return DomainResult<DirectRatchetSession>.Success(session);
    }
}
