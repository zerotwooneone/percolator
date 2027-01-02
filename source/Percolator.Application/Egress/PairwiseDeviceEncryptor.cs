using System.Security.Cryptography;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Handshake;
using Percolator.Application.Ports;
using Percolator.Application.Services;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Application.Egress;

/// <summary>
/// Drain-time per-device Double Ratchet &amp; 0-RTT PQXDH encryptor for
/// <see cref="OutboxPayloadKind.PairwisePlaintext"/> outbox jobs (mirroring Signal's
/// <c>SignalServiceMessageSender.getEncryptedMessages</c>).
/// Reuses cached per-device ciphertexts across mismatch and outage retries (zero Double
/// Ratchet double-step) and packs newly discovered <c>Missing</c> or reset <c>Stale</c>
/// devices directly into 0-RTT <c>PreKey</c> handshake envelopes carrying the triggering
/// padded plaintext.
/// </summary>
public interface IPairwiseDeviceEncryptor
{
    ValueTask<DomainResult> EncryptForTargetDevicesAsync(
        OutboxJob job,
        IReadOnlyDictionary<DeviceId, PreKeyBundle>? healedBundles = null,
        CancellationToken ct = default);
}

public sealed class PairwiseDeviceEncryptor : IPairwiseDeviceEncryptor
{
    private readonly IPeerDeviceRegistrationStore _deviceStore;
    private readonly IPeerContactRepository _contactRepo;
    private readonly IRatchetSessionRepository _sessionRepo;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly ISessionWirePacker _wirePacker;
    private readonly IChannelLockService _channelLockService;
    private readonly IRelayAnonymousPreKeyClient _anonymousPreKeyClient;
    private readonly IPeerMailboxRoutingRepository _routingRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly GroupSendEndorsementCoordinator _endorsementCoordinator;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IPeerIdentityKeyPinStore _identityKeyPinStore;
    private readonly IRelayDirectory _relayDirectory;

    public PairwiseDeviceEncryptor(
        IPeerDeviceRegistrationStore deviceStore,
        IPeerContactRepository contactRepo,
        IRatchetSessionRepository sessionRepo,
        ILocalIdentityKeyStore identityKeyStore,
        ICryptoEngine cryptoEngine,
        ISessionWirePacker wirePacker,
        IChannelLockService channelLockService,
        IRelayAnonymousPreKeyClient anonymousPreKeyClient,
        IPeerMailboxRoutingRepository routingRepo,
        IChannelRepository channelRepo,
        GroupSendEndorsementCoordinator endorsementCoordinator,
        IDateTimeProvider timeProvider,
        IPeerIdentityKeyPinStore identityKeyPinStore,
        IRelayDirectory relayDirectory)
    {
        _deviceStore = deviceStore ?? throw new ArgumentNullException(nameof(deviceStore));
        _contactRepo = contactRepo ?? throw new ArgumentNullException(nameof(contactRepo));
        _sessionRepo = sessionRepo ?? throw new ArgumentNullException(nameof(sessionRepo));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _wirePacker = wirePacker ?? throw new ArgumentNullException(nameof(wirePacker));
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _anonymousPreKeyClient = anonymousPreKeyClient ?? throw new ArgumentNullException(nameof(anonymousPreKeyClient));
        _routingRepo = routingRepo ?? throw new ArgumentNullException(nameof(routingRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _endorsementCoordinator = endorsementCoordinator ?? throw new ArgumentNullException(nameof(endorsementCoordinator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _identityKeyPinStore = identityKeyPinStore ?? throw new ArgumentNullException(nameof(identityKeyPinStore));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
    }

    public async ValueTask<DomainResult> EncryptForTargetDevicesAsync(
        OutboxJob job,
        IReadOnlyDictionary<DeviceId, PreKeyBundle>? healedBundles = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!job.RecipientIdentityId.HasValue)
        {
            return DomainResult.Failure(new DomainError("RECIPIENT_REQUIRED", "Pairwise outbox job requires a RecipientIdentityId."));
        }

        var targetId = job.RecipientIdentityId.Value;
        var relayEndpoint = job.Route.RelayEndpoint;
        var pairwiseLockId = ChannelId.DeterministicForDirect(job.OwnerIdentityId, targetId, job.Route.RelayIdentityId);

        using (await _channelLockService.AcquireLockAsync(pairwiseLockId, ct).ConfigureAwait(false))
        {
            // Re-validate consent basis inside the gate: an outbox job can outlive peer
            // deletion or blocking (dequeued into memory before the rows were removed).
            // With no usable contact and no surviving channel there is no consent basis —
            // abort rather than re-create session state for a forgotten or blocked peer.
            var contact = await _contactRepo.GetByPeerIdAsync(job.OwnerIdentityId, targetId, ct).ConfigureAwait(false);
            var contactUsable = contact != null
                && contact.TrustLevel != PeerTrustLevel.Blocked
                && contact.State is ContactState.Active or ContactState.PendingOutbound;
            if (!contactUsable &&
                await _channelRepo.GetDirectByIdAsync(job.ChannelId, ct).ConfigureAwait(false) == null &&
                await _channelRepo.GetGroupByIdAsync(job.ChannelId, ct).ConfigureAwait(false) == null)
            {
                return DomainResult.Failure(new DomainError(
                    "CONTACT_TEARDOWN", "Recipient contact/channel was deleted or blocked before this outbox job was encrypted."));
            }

            var targets = await ResolveTargetDeviceMapAsync(job, targetId, ct).ConfigureAwait(false);
            if (targets.Count == 0)
            {
                return DomainResult.Failure(new DomainError("NO_RECIPIENT_DEVICES", $"No known devices for recipient {targetId}."));
            }

            // Remove any stale cached entries for devices no longer in the target set.
            foreach (var cachedDevice in job.CachedDevicePayloads.Keys.ToArray())
            {
                if (!targets.ContainsKey(cachedDevice))
                {
                    job.RemoveCachedDevicePayload(cachedDevice);
                }
            }

            foreach (var (deviceId, regId) in targets)
            {
                // 1) Cache hit: reuse already-stepped ciphertext untouched (zero Double Ratchet double-step!).
                if (job.CachedDevicePayloads.TryGetValue(deviceId, out var existingCached) &&
                    !existingCached.WireBytes.IsEmpty &&
                    (!regId.IsValid || !existingCached.RegistrationId.IsValid || existingCached.RegistrationId == regId))
                {
                    continue;
                }

                // 2) Existing Double Ratchet session -> step sending chain & pack DirectRatchetMessage (Whisper).
                //    While the session's PreKey initiation is still unacknowledged, wrap the inner
                //    DirectSessionPackageProto in a PreKey envelope so the responder can always
                //    reconstruct the session (libsignal UnacknowledgedPreKeyState).
                var record = await _sessionRepo.GetRecordAsync(
                    job.OwnerIdentityId, job.SenderDeviceId, targetId, deviceId, job.Route.RelayIdentityId, ct).ConfigureAwait(false);
                var session = record?.ActiveSession;
                if (session != null)
                {
                    var pending = session.PendingPreKey;
                    if (pending != null && _timeProvider.UtcNow - pending.EstablishedAtUtc > DirectRatchetSession.MaxUnacknowledgedAge)
                    {
                        record!.ArchiveCurrentActiveSession();
                        await _sessionRepo.SaveRecordAsync(record, ct).ConfigureAwait(false);
                        session = null;
                    }
                    else
                    {
                        record!.OnSend();
                        var stepResult = session.StepSendingChain(_cryptoEngine);
                        if (stepResult.IsFailure)
                        {
                            return DomainResult.Failure(stepResult.Error!);
                        }

                        var (msgCounter, msgKey, localEphemeralKey) = stepResult.Value;
                        var header = new RatchetHeader(
                            localEphemeralKey ?? session.LocalEphemeralPublicKey!,
                            msgCounter,
                            session.PreviousSendingChainLength);

                        byte[] ciphertext;
                        using (msgKey)
                        using (var expanded = msgKey.Expand(msgCounter))
                        {
                            ciphertext = _cryptoEngine.EncryptAesGcm(
                                expanded.CipherKey,
                                expanded.Nonce,
                                job.Payload.Span,
                                DirectRatchetSession.BuildCanonicalAssociatedData(
                                    session.LocalIdentityKey, session.RemoteIdentityKey, header));
                        }

                        await _sessionRepo.SaveRecordAsync(record, ct).ConfigureAwait(false);
                        var innerDirectBytes = _wirePacker.PackDirectRatchetMessage(header, ciphertext);
                        var wireBytes = pending != null
                            ? _wirePacker.PackHandshakeMessage(pending.ToHandshakeHeader(), innerDirectBytes)
                            : innerDirectBytes;
                        job.SetCachedDevicePayload(deviceId, regId, wireBytes);
                        continue;
                    }
                }

                // 3) No active session (newly linked MissingDevice or reset StaleDevice) ->
                //    0-RTT PQXDH PreKey envelope carrying job.Payload directly!
                PreKeyBundle? bundle = null;
                healedBundles?.TryGetValue(deviceId, out bundle);
                bundle ??= await FetchAndVerifyBundleAsync(job, targetId, deviceId, ct).ConfigureAwait(false);
                if (bundle == null)
                {
                    return DomainResult.Failure(new DomainError(
                        "SESSION_NOT_FOUND",
                        $"No active session or verifiable pre-key bundle available for {targetId}:{deviceId.Value}."));
                }

                var preKeyResult = await EncryptZeroRttPreKeyAsync(job, targetId, bundle, ct).ConfigureAwait(false);
                if (preKeyResult.IsFailure)
                {
                    return DomainResult.Failure(preKeyResult.Error!);
                }

                job.SetCachedDevicePayload(deviceId, bundle.RegistrationId, preKeyResult.Value);
            }
        }

        return DomainResult.Success();
    }

    private async Task<Dictionary<DeviceId, RegistrationId>> ResolveTargetDeviceMapAsync(
        OutboxJob job,
        PublicIdentityId targetId,
        CancellationToken ct)
    {
        var stored = await _deviceStore.GetDeviceMapAsync(job.OwnerIdentityId, targetId, job.Route.RelayIdentityId, ct).ConfigureAwait(false);
        if (stored.Count > 0)
        {
            return new Dictionary<DeviceId, RegistrationId>(stored);
        }

        var result = new Dictionary<DeviceId, RegistrationId>();
        var contact = await _contactRepo.GetByPeerIdAsync(job.OwnerIdentityId, targetId, ct).ConfigureAwait(false);
        if (contact != null)
        {
            foreach (var d in contact.RegisteredDevices)
            {
                result[d] = default;
            }
        }

        if (result.Count == 0)
        {
            result[DeviceId.Primary] = default;
        }

        return result;
    }

    private async Task<PreKeyBundle?> FetchAndVerifyBundleAsync(
        OutboxJob job,
        PublicIdentityId targetId,
        DeviceId deviceId,
        CancellationToken ct)
    {
        var endpoint = job.Route.RelayEndpoint;
        var uak = job.Route.TargetDeliveryToken;
        if (uak == null)
        {
            var route = await _routingRepo.GetRouteForExchangeAsync(job.OwnerIdentityId, targetId, job.Route.RelayIdentityId, _timeProvider.UtcNow, ct).ConfigureAwait(false);
            uak = route?.DeliveryToken;
        }

        GroupSendFullTokenBytes? gseToken = null;
        if (uak == null)
        {
            var group = await _channelRepo.GetGroupByIdAsync(job.ChannelId, ct).ConfigureAwait(false);
            if (group != null)
            {
                var gse = await _endorsementCoordinator.BuildSingleMemberTokenAsync(job.ChannelId, job.OwnerIdentityId, targetId, ct).ConfigureAwait(false);
                if (gse.IsSuccess)
                {
                    gseToken = gse.Value;
                }
            }
        }

        var fetch = await _anonymousPreKeyClient.FetchPreKeyBundleAnonymousAsync(
            endpoint, targetId, deviceId, uak, gseToken, ct).ConfigureAwait(false);
        if (fetch.IsFailure || fetch.Value == null)
        {
            return null;
        }

        var bundle = fetch.Value;
        if (bundle.DeviceId != deviceId)
        {
            return null;
        }

        var contact = await _contactRepo.GetByPeerIdAsync(job.OwnerIdentityId, targetId, ct).ConfigureAwait(false);
        var pinnedKey = contact?.PrimaryPublicKey
            ?? await _identityKeyPinStore.GetPinnedKeyAsync(job.OwnerIdentityId, targetId, ct).ConfigureAwait(false);
        // For a pinned contact or previously seen peer, strictly enforce key equality;
        // for a first-ever Group V2 co-member (authenticated via GroupSendFullToken), TOFU-verify
        // the bundle's self-signatures and pin bundle.IdentityKey in _identityKeyPinStore below.
        var verificationKey = pinnedKey ?? (gseToken != null ? bundle.IdentityKey : null);
        if (verificationKey == null ||
            (pinnedKey != null && !bundle.IdentityKey.Equals(pinnedKey)) ||
            !_cryptoEngine.VerifyEd25519Signature(verificationKey, bundle.SignedPreKey.Span, bundle.SignedPreKeySignature.Span) ||
            !_cryptoEngine.VerifyEd25519Signature(verificationKey, bundle.PqPreKeyPublic.Span, bundle.PqPreKeySignature.Span))
        {
            return null;
        }

        var pinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
            job.OwnerIdentityId, targetId, bundle.IdentityKey, _timeProvider.UtcNow, IdentityTrustDirection.Sending, ct).ConfigureAwait(false);
        if (pinOutcome == IdentityPinOutcome.KeyMismatch)
        {
            return null;
        }

        await _deviceStore.UpsertAsync(job.OwnerIdentityId, targetId, job.Route.RelayIdentityId, deviceId, bundle.RegistrationId, ct).ConfigureAwait(false);
        return bundle;
    }

    private async Task<DomainResult<ReadOnlyMemory<byte>>> EncryptZeroRttPreKeyAsync(
        OutboxJob job,
        PublicIdentityId targetId,
        PreKeyBundle bundle,
        CancellationToken ct)
    {
        using var identityPrivateKey = await _identityKeyStore.GetIdentityPrivateKeyAsync(job.OwnerIdentityId, ct).ConfigureAwait(false);
        var ownerPublicKey = await _identityKeyStore.GetIdentityPublicKeyAsync(job.OwnerIdentityId, ct).ConfigureAwait(false);
        if (identityPrivateKey == null || ownerPublicKey == null)
        {
            return DomainResult<ReadOnlyMemory<byte>>.Failure(new DomainError(
                "IDENTITY_KEY_NOT_FOUND", "Local identity keys are required for 0-RTT PreKey encryption."));
        }

        var x3dh = X3dhAgreement.Initiate(identityPrivateKey.Span, ownerPublicKey, bundle, _cryptoEngine);
        if (x3dh.IsFailure)
        {
            return DomainResult<ReadOnlyMemory<byte>>.Failure(x3dh.Error!);
        }

        var sessionResult = DirectRatchetSession.CreateFromX3dhInitiator(
            job.OwnerIdentityId,
            job.SenderDeviceId,
            targetId,
            bundle.DeviceId,
            x3dh.Value!,
            bundle.SignedPreKey,
            bundle.IdentityKey,
            _cryptoEngine);
        if (sessionResult.IsFailure)
        {
            return DomainResult<ReadOnlyMemory<byte>>.Failure(sessionResult.Error!);
        }

        var session = sessionResult.Value!;
        var tokensResult = await _relayDirectory.GetMailboxTokensAsync(
            job.OwnerIdentityId, job.SenderDeviceId, job.Route.RelayIdentityId, ct).ConfigureAwait(false);
        if (tokensResult.IsFailure || tokensResult.Value == null)
        {
            return DomainResult<ReadOnlyMemory<byte>>.Failure(new DomainError(
                "MAILBOX_TOKENS_MISSING",
                "Cannot send a PreKey handshake without the local device's mailbox token triad for the relay."));
        }

        var stepResult = session.StepSendingChain(_cryptoEngine);
        if (stepResult.IsFailure)
        {
            return DomainResult<ReadOnlyMemory<byte>>.Failure(stepResult.Error!);
        }

        var (counter, messageKey, localEphemeralKey) = stepResult.Value;
        var ratchetHeader = new RatchetHeader(
            localEphemeralKey ?? session.LocalEphemeralPublicKey!,
            counter,
            session.PreviousSendingChainLength);
        byte[] encryptedInitialPayload;
        using (messageKey)
        using (var expanded = messageKey.Expand(counter))
        {
            var aeadCiphertext = _cryptoEngine.EncryptAesGcm(
                expanded.CipherKey,
                expanded.Nonce,
                job.Payload.Span,
                DirectRatchetSession.BuildCanonicalAssociatedData(ownerPublicKey, bundle.IdentityKey, ratchetHeader));
            encryptedInitialPayload = _wirePacker.PackDirectRatchetMessage(ratchetHeader, aeadCiphertext).ToArray();
        }

        uint? opkId = bundle.OneTimePreKey != null ? bundle.OneTimePreKeyId : null;
        var record = await _sessionRepo.GetRecordAsync(
                job.OwnerIdentityId, job.SenderDeviceId, targetId, bundle.DeviceId, job.Route.RelayIdentityId, ct).ConfigureAwait(false)
            ?? new DirectRatchetSessionRecord(job.OwnerIdentityId, job.SenderDeviceId, targetId, bundle.DeviceId, job.Route.RelayIdentityId);
        var pending = new UnacknowledgedPreKeyState(
            ownerPublicKey,
            x3dh.Value!.EphemeralPublicKey,
            bundle.SignedPreKeyId,
            opkId,
            bundle.PqPreKeyId,
            x3dh.Value!.PqKemCiphertext,
            _timeProvider.UtcNow,
            tokensResult.Value.RegistrationId);
        session.SetPendingPreKey(pending);
        record.InstallLocalInitiation(session);
        record.OnSend();
        await _sessionRepo.SaveRecordAsync(record, ct).ConfigureAwait(false);
        await _deviceStore.UpsertAsync(job.OwnerIdentityId, targetId, job.Route.RelayIdentityId, bundle.DeviceId, bundle.RegistrationId, ct).ConfigureAwait(false);

        var packed = _wirePacker.PackHandshakeMessage(pending.ToHandshakeHeader(), encryptedInitialPayload);
        return DomainResult<ReadOnlyMemory<byte>>.Success(packed);
    }
}
