using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Percolator.Application.Connections.Events;
using Percolator.Application.Groups;
using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Application.Profiles;
using Percolator.Application.Security;
using Percolator.Application.Services;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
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
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Handshake;

/// <summary>
/// Inbound (responder) side of the pairwise X3DH handshake: quarantine for unknown senders,
/// session derivation for approved contacts, initial-payload dispatch through
/// <see cref="IAppRouter"/>, and completion of pending handshakes after contact approval.
/// </summary>
public sealed class HandshakeResponder : IHandshakeResponder
{
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly IPrivatePreKeyStore _preKeyStore;
    private readonly IPeerContactRepository _contactRepo;
    private readonly IContactRequestCoordinator _contactCoordinator;
    private readonly IRatchetSessionRepository _sessionRepo;
    private readonly IPendingHandshakeRepository _pendingHandshakeRepo;
    private readonly IHandshakeReplayFilter _replayFilter;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IAppRouter _appRouter;
    private readonly IEventPublisher _eventPublisher;
    private readonly IChannelRepository _channelRepo;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IPeerDeviceRegistrationStore _deviceRegistrationStore;
    private readonly IGroupKeyDistributionService _groupKeyDistributionService;
    private readonly PendingGroupMembershipConfirmer _pendingMembershipConfirmer;
    private readonly IPeerIdentityKeyPinStore _identityKeyPinStore;
    private readonly IChannelLockService _channelLockService;
    private readonly ISessionWirePacker _wirePacker;
    private readonly IPairwisePayloadSender _payloadSender;
    private readonly IInitialHandshakePayloadProvider _initialPayloadProvider;
    private readonly ShareBackRateLimiter _shareBackRateLimiter;
    private readonly ILogger<HandshakeResponder> _logger;

    public HandshakeResponder(
        ILocalIdentityKeyStore identityKeyStore,
        IPrivatePreKeyStore preKeyStore,
        IPeerContactRepository contactRepo,
        IContactRequestCoordinator contactCoordinator,
        IRatchetSessionRepository sessionRepo,
        IPendingHandshakeRepository pendingHandshakeRepo,
        IHandshakeReplayFilter replayFilter,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        IAppRouter appRouter,
        IEventPublisher eventPublisher,
        IChannelRepository channelRepo,
        ILocalDeviceContext localDeviceContext,
        IPeerDeviceRegistrationStore deviceRegistrationStore,
        IGroupKeyDistributionService groupKeyDistributionService,
        PendingGroupMembershipConfirmer pendingMembershipConfirmer,
        IPeerIdentityKeyPinStore identityKeyPinStore,
        IChannelLockService channelLockService,
        ISessionWirePacker wirePacker,
        IPairwisePayloadSender payloadSender,
        IInitialHandshakePayloadProvider initialPayloadProvider,
        ShareBackRateLimiter shareBackRateLimiter,
        ILogger<HandshakeResponder> logger)
    {
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _preKeyStore = preKeyStore ?? throw new ArgumentNullException(nameof(preKeyStore));
        _contactRepo = contactRepo ?? throw new ArgumentNullException(nameof(contactRepo));
        _contactCoordinator = contactCoordinator ?? throw new ArgumentNullException(nameof(contactCoordinator));
        _sessionRepo = sessionRepo ?? throw new ArgumentNullException(nameof(sessionRepo));
        _pendingHandshakeRepo = pendingHandshakeRepo ?? throw new ArgumentNullException(nameof(pendingHandshakeRepo));
        _replayFilter = replayFilter ?? throw new ArgumentNullException(nameof(replayFilter));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _appRouter = appRouter ?? throw new ArgumentNullException(nameof(appRouter));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _deviceRegistrationStore = deviceRegistrationStore ?? throw new ArgumentNullException(nameof(deviceRegistrationStore));
        _groupKeyDistributionService = groupKeyDistributionService ?? throw new ArgumentNullException(nameof(groupKeyDistributionService));
        _pendingMembershipConfirmer = pendingMembershipConfirmer ?? throw new ArgumentNullException(nameof(pendingMembershipConfirmer));
        _identityKeyPinStore = identityKeyPinStore ?? throw new ArgumentNullException(nameof(identityKeyPinStore));
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _wirePacker = wirePacker ?? throw new ArgumentNullException(nameof(wirePacker));
        _payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
        _initialPayloadProvider = initialPayloadProvider ?? throw new ArgumentNullException(nameof(initialPayloadProvider));
        _shareBackRateLimiter = shareBackRateLimiter ?? throw new ArgumentNullException(nameof(shareBackRateLimiter));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask<DomainResult> ReceiveInvitationAsync(
        InboundHandshakeEnvelope envelope,
        CancellationToken ct = default)
    {
        var contact = await _contactRepo.GetByPeerIdAsync(envelope.RecipientIdentityId, envelope.SenderIdentityId, ct);
        if (contact != null && contact.TrustLevel == PeerTrustLevel.Blocked)
        {
            return DomainResult.Failure(new DomainError("CONTACT_BLOCKED", "Sender is blocked."));
        }

        if (contact == null || contact.State is ContactState.PendingApproval or ContactState.Rejected)
        {
            if (await IsActiveGroupCoMemberAsync(envelope, ct).ConfigureAwait(false))
            {
                var pinnedKey = await _identityKeyPinStore.GetPinnedKeyAsync(envelope.RecipientIdentityId, envelope.SenderIdentityId, ct).ConfigureAwait(false);
                if (pinnedKey != null && !envelope.SenderIdentityKey.Equals(pinnedKey))
                {
                    return DomainResult.Failure(new DomainError(
                        "IDENTITY_KEY_MISMATCH",
                        "Group co-member handshake identity key does not match pinned identity key."));
                }

                var pinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
                    envelope.RecipientIdentityId,
                    envelope.SenderIdentityId,
                    envelope.SenderIdentityKey,
                    _timeProvider.UtcNow,
                    IdentityTrustDirection.Receiving,
                    ct).ConfigureAwait(false);
                if (pinOutcome == IdentityPinOutcome.KeyMismatch)
                {
                    return DomainResult.Failure(new DomainError(
                        "IDENTITY_KEY_MISMATCH",
                        "Group co-member handshake identity key does not match pinned identity key."));
                }
                if (pinOutcome == IdentityPinOutcome.KeyRotatedNeedsApproval)
                {
                    await _eventPublisher.PublishAsync(new PeerIdentityKeyChangedEvent(
                        envelope.RecipientIdentityId, envelope.SenderIdentityId, _timeProvider.UtcNow), ct).ConfigureAwait(false);
                }

                return await ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: true, InvitationProvenance.LiveDrain, ct).ConfigureAwait(false);
            }

            await _pendingHandshakeRepo.SavePendingHandshakeAsync(
                envelope.RecipientIdentityId, envelope.SenderIdentityId, envelope, ct);

            var coordResult = await _contactCoordinator.HandleInboundRequestAsync(
                envelope.RecipientIdentityId,
                envelope.SenderIdentityId,
                envelope.SenderIdentityKey,
                proposedNickname: envelope.SenderIdentityId.ToString(),
                ct);

            if (!coordResult.IsSuccess)
            {
                return DomainResult.Failure(coordResult.Error!);
            }

            return DomainResult.Success();
        }

        // Non-quarantined contact (Active / PendingOutbound) -> verify pinned contact key before any OPK consumption.
        if (contact!.PrimaryPublicKey != null && !envelope.SenderIdentityKey.Equals(contact.PrimaryPublicKey))
        {
            return DomainResult.Failure(new DomainError(
                "IDENTITY_KEY_MISMATCH",
                "Handshake sender identity key does not match the pinned contact identity key."));
        }

        var activePinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
            envelope.RecipientIdentityId,
            envelope.SenderIdentityId,
            envelope.SenderIdentityKey,
            _timeProvider.UtcNow,
            IdentityTrustDirection.Receiving,
            ct).ConfigureAwait(false);
        if (activePinOutcome == IdentityPinOutcome.KeyMismatch)
        {
            return DomainResult.Failure(new DomainError(
                "IDENTITY_KEY_MISMATCH",
                "Contact handshake identity key does not match pinned identity key."));
        }
        if (activePinOutcome == IdentityPinOutcome.KeyRotatedNeedsApproval)
        {
            await _eventPublisher.PublishAsync(new PeerIdentityKeyChangedEvent(
                envelope.RecipientIdentityId, envelope.SenderIdentityId, _timeProvider.UtcNow), ct).ConfigureAwait(false);
        }

        return await ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: false, InvitationProvenance.LiveDrain, ct);
    }

    private async Task<bool> IsActiveGroupCoMemberAsync(InboundHandshakeEnvelope envelope, CancellationToken ct)
    {
        if (envelope.GroupChannelId.HasValue && envelope.GroupChannelId.Value.IsValid)
        {
            var group = await _channelRepo.GetGroupByIdAsync(envelope.GroupChannelId.Value, ct).ConfigureAwait(false);
            if (group != null &&
                group.ActiveMembers.Any(m => m.Id == envelope.RecipientIdentityId))
            {
                if (group.ActiveMembers.Any(m => m.Id == envelope.SenderIdentityId))
                {
                    return true;
                }

                if (group.PendingMembers.Any(m => m.Id == envelope.SenderIdentityId))
                {
                    if (await _pendingMembershipConfirmer.TryConfirmActiveMembershipAsync(
                            group.Id, envelope.RecipientIdentityId, envelope.SenderIdentityId, ct).ConfigureAwait(false))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        var groups = await _channelRepo.GetAllGroupsForOwnerAsync(envelope.RecipientIdentityId, ct).ConfigureAwait(false);
        if (groups.Any(g =>
            g.ActiveMembers.Any(m => m.Id == envelope.RecipientIdentityId) &&
            g.ActiveMembers.Any(m => m.Id == envelope.SenderIdentityId)))
        {
            return true;
        }

        var pendingCandidates = groups
            .Where(g =>
                g.ActiveMembers.Any(m => m.Id == envelope.RecipientIdentityId) &&
                g.PendingMembers.Any(m => m.Id == envelope.SenderIdentityId))
            .ToArray();

        foreach (var candidate in pendingCandidates)
        {
            if (await _pendingMembershipConfirmer.TryConfirmActiveMembershipAsync(
                    candidate.Id, envelope.RecipientIdentityId, envelope.SenderIdentityId, ct).ConfigureAwait(false))
            {
                return true;
            }
        }

        return false;
    }

    public async ValueTask<DomainResult> CompletePendingHandshakeAsync(
        PublicIdentityId recipientId,
        PublicIdentityId senderId,
        CancellationToken ct = default)
    {
        var envelopes = await _pendingHandshakeRepo.GetPendingHandshakesAsync(recipientId, senderId, ct);
        if (envelopes.Count == 0)
        {
            return DomainResult.Failure(new DomainError(
                "PENDING_HANDSHAKE_NOT_FOUND", $"No pending handshake envelope found for sender '{senderId}'."));
        }

        DomainResult? firstFailure = null;
        foreach (var envelope in envelopes)
        {
            var result = await ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: false, InvitationProvenance.PendingApprovalCompletion, ct);
            if (result.IsFailure && firstFailure == null)
            {
                firstFailure = result;
            }
        }

        if (firstFailure != null)
        {
            return firstFailure.Value;
        }

        await _pendingHandshakeRepo.DeletePendingHandshakesAsync(recipientId, senderId, ct);
        return DomainResult.Success();
    }

    private enum InvitationProvenance
    {
        LiveDrain,
        PendingApprovalCompletion,
    }

    private async ValueTask<DomainResult> ProcessActiveInvitationAsync(
        InboundHandshakeEnvelope envelope,
        bool isGroupCoMemberOnly,
        InvitationProvenance provenance,
        CancellationToken ct)
    {
        var localDeviceId = envelope.RecipientDeviceId ?? _localDeviceContext.LocalDeviceId;

        // Responder-side per-exchange channel resolution. RelayEndpoint provenance comes
        // from the node's own trusted drain target, never from a peer-supplied field.
        // The effective endpoint is the trusted drain provenance when present; the canonical
        // fallback only applies to isolated unit tests constructing envelopes directly. Both
        // sides of a real exchange always resolve concrete endpoints, so channel ids,
        // pairwise locks, and session keys stay consistent per relay.
        var effectiveRelayEndpoint = envelope.RelayEndpoint ?? RelayEndpointFallback.Canonical;
        if (!envelope.RelayIdentityId.HasValue)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_IDENTITY", "Handshake envelope carries no relay identity provenance."));
        }
        var pairwiseScopedId = ChannelId.DeterministicForDirect(envelope.RecipientIdentityId, envelope.SenderIdentityId, envelope.RelayIdentityId.Value);
        var channelId = envelope.GroupChannelId.HasValue && envelope.GroupChannelId.Value.IsValid
            ? envelope.GroupChannelId.Value
            : pairwiseScopedId;

        byte[]? decryptedToDispatch = null;
        var committedFreshPeerInitiation = false;
        AppId? dispatchedAppId = null;
        var pairwiseLockId = pairwiseScopedId;
        using (await _channelLockService.AcquireLockAsync(pairwiseLockId, ct).ConfigureAwait(false))
        {
            // Re-validate consent inside the gate: peer deletion holds this same lock while
            // tearing down state, so the contact snapshot taken before the gate can be stale.
            if (!isGroupCoMemberOnly)
            {
                var currentContact = await _contactRepo.GetByPeerIdAsync(
                    envelope.RecipientIdentityId, envelope.SenderIdentityId, ct).ConfigureAwait(false);
                if (currentContact == null ||
                    currentContact.TrustLevel == PeerTrustLevel.Blocked ||
                    currentContact.State is ContactState.PendingApproval or ContactState.Rejected)
                {
                    return DomainResult.Failure(new DomainError(
                        DomainErrorCodes.ContactTeardown,
                        "Contact was deleted or restaged before handshake processing completed."));
                }
            }

            var record = await _sessionRepo.GetRecordAsync(
                    envelope.RecipientIdentityId,
                    localDeviceId,
                    envelope.SenderIdentityId,
                    envelope.SenderDeviceId,
                    envelope.RelayIdentityId.Value,
                    ct).ConfigureAwait(false)
                ?? new DirectRatchetSessionRecord(
                    envelope.RecipientIdentityId,
                    localDeviceId,
                    envelope.SenderIdentityId,
                    envelope.SenderDeviceId,
                    envelope.RelayIdentityId.Value);

            var matched = record.FindSessionByInitiatorBaseKey(envelope.SenderEphemeralKey);
            if (matched.HasValue)
            {
                // Case 1: follow-up PreKey message on an existing session (libsignal
                // may_match_retransmitted_initiation) — no X3DH, no pre-key consumption.
                var matchedSession = matched.Value.Session;
                if (matchedSession.Origin is RatchetSessionOrigin.LocalNew or RatchetSessionOrigin.LocalAcked)
                {
                    return DomainResult.Failure(new DomainError(
                        "INVALID_PREKEY_SESSION_ORIGIN",
                        "PreKey message base key matches a locally initiated session."));
                }

                if (!matchedSession.RemoteIdentityKey.Equals(envelope.SenderIdentityKey))
                {
                    return DomainResult.Failure(new DomainError(
                        "IDENTITY_KEY_MISMATCH",
                        "PreKey sender identity key does not match the session's remote identity key."));
                }

                if (envelope.EncryptedPayload.Length == 0)
                {
                    return DomainResult.Success();
                }

                var trialSession = matchedSession.Clone();
                var decryptResult = DecryptInnerHandshakePayload(
                    trialSession, trialSession.LocalIdentityKey, channelId, envelope);
                if (decryptResult.IsFailure)
                {
                    trialSession.Zeroize();
                    if (decryptResult.Error.Code == "DUPLICATE_MESSAGE")
                    {
                        return DomainResult.Success();
                    }

                    return DomainResult.Failure(decryptResult.Error);
                }

                decryptedToDispatch = decryptResult.Value;

                // Identity-key pin — post-AEAD (a forged claimed key is never written to
                // the pin store) but pre-commit, so a KeyMismatch leaves zero side effects.
                var keyPinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
                    envelope.RecipientIdentityId,
                    envelope.SenderIdentityId,
                    envelope.SenderIdentityKey,
                    _timeProvider.UtcNow,
                    IdentityTrustDirection.Receiving,
                    ct).ConfigureAwait(false);
                if (keyPinOutcome == IdentityPinOutcome.KeyMismatch)
                {
                    return DomainResult.Failure(new DomainError(
                        "IDENTITY_KEY_MISMATCH", "Sender identity key does not match pinned identity key."));
                }
                if (keyPinOutcome == IdentityPinOutcome.KeyRotatedNeedsApproval)
                {
                    await _eventPublisher.PublishAsync(new PeerIdentityKeyChangedEvent(
                        envelope.RecipientIdentityId, envelope.SenderIdentityId, _timeProvider.UtcNow), ct).ConfigureAwait(false);
                }

                if (matched.Value.IsActive)
                {
                    record.ReplaceActiveSession(trialSession);
                    record.OnReceiveActive();
                }
                else
                {
                    record.ReplaceArchivedSession(matched.Value.ArchivedIndex, trialSession);
                    record.OnReceiveInactive(trialSession);
                }

                await _sessionRepo.SaveRecordAsync(record, ct).ConfigureAwait(false);
                await _deviceRegistrationStore.UpsertAsync(
                    envelope.RecipientIdentityId, envelope.SenderIdentityId, envelope.RelayIdentityId.Value,
                    envelope.SenderDeviceId, envelope.SenderRegistrationId, ct).ConfigureAwait(false);
            }
            else
            {
                // Case 2: fresh InitiatorBaseKey — a greeting-less initiation is
                // unverifiable: X3DH alone proves no eph_priv possession (the KEM
                // ciphertext is forgeable with the public key), so committing here
                // would install a session an attacker could have fabricated and burn
                // the referenced pre-keys. libsignal's PreKeySignalMessage always
                // carries an inner message — reject fail-closed before any pre-key work.
                if (envelope.EncryptedPayload.Length == 0)
                {
                    return DomainResult.Failure(new DomainError(
                        "HANDSHAKE_PAYLOAD_REQUIRED",
                        "Fresh PreKey initiations must carry an encrypted inner payload."));
                }

                // Non-destructive pre-key reads, X3DH + AEAD verify on a candidate
                // session; the replay filters and pre-key consumption only run after
                // AEAD succeeds.
                var signedPreKeyPriv = await _preKeyStore.GetSignedPreKeyPrivateAsync(
                    envelope.RecipientIdentityId,
                    localDeviceId,
                    new SignedPreKeyId(envelope.SignedPreKeyId),
                    ct);

                if (signedPreKeyPriv == null)
                {
                    return DomainResult.Failure(new DomainError("SIGNED_PREKEY_MISSING", "Signed pre-key private key is missing."));
                }

                EphemeralPrivateKey? oneTimeKeyPriv = null;
                if (envelope.OneTimePreKeyId.HasValue)
                {
                    oneTimeKeyPriv = await _preKeyStore.GetOneTimePreKeyPrivateAsync(
                        envelope.RecipientIdentityId, localDeviceId, envelope.OneTimePreKeyId.Value, ct);
                }

                // PQOPK-first lookup — non-destructive; fall back to the last-resort PQSPK
                // (retained, never deleted) when the id matches no one-time key.
                var storedPqKey = await _preKeyStore.GetPqOneTimePreKeyAsync(
                    envelope.RecipientIdentityId, localDeviceId, envelope.PqPreKeyId, ct);
                storedPqKey ??= await _preKeyStore.GetPqSignedPreKeyAsync(
                    envelope.RecipientIdentityId, localDeviceId, envelope.PqPreKeyId, ct);

                if (storedPqKey == null)
                {
                    signedPreKeyPriv.Dispose();
                    oneTimeKeyPriv?.Dispose();
                    return DomainResult.Failure(new DomainError("PQ_PREKEY_MISSING", "PQ pre-key private key is missing."));
                }

                using var receiverIdentityPriv = await _identityKeyStore.GetIdentityPrivateKeyAsync(envelope.RecipientIdentityId, ct);
                if (receiverIdentityPriv == null)
                {
                    signedPreKeyPriv.Dispose();
                    oneTimeKeyPriv?.Dispose();
                    storedPqKey.PrivateKey.Dispose();
                    return DomainResult.Failure(new DomainError("IDENTITY_KEY_MISSING", "Receiver identity private key is missing."));
                }

                var receiverIdentityPub = await _identityKeyStore.GetIdentityPublicKeyAsync(envelope.RecipientIdentityId, ct);
                if (receiverIdentityPub == null)
                {
                    signedPreKeyPriv.Dispose();
                    oneTimeKeyPriv?.Dispose();
                    storedPqKey.PrivateKey.Dispose();
                    return DomainResult.Failure(new DomainError("IDENTITY_KEY_MISSING", "Receiver identity public key is missing."));
                }

                ReadOnlySpan<byte> opkSpan = oneTimeKeyPriv != null ? oneTimeKeyPriv.Span : default;

                var masterSecretResult = X3dhAgreement.Receive(
                    receiverIdentityPriv.Span,
                    signedPreKeyPriv.Span,
                    opkSpan,
                    storedPqKey.PrivateKey,
                    envelope.SenderIdentityKey,
                    envelope.SenderEphemeralKey,
                    envelope.PqKemCiphertext,
                    _cryptoEngine);

                signedPreKeyPriv.Dispose();
                oneTimeKeyPriv?.Dispose();
                // Owned clone per the IPrivatePreKeyStore contract — zeroizing here does not
                // destroy a retained PQSPK generation.
                storedPqKey.PrivateKey.Dispose();

                if (!masterSecretResult.IsSuccess)
                {
                    return DomainResult.Failure(masterSecretResult.Error!);
                }

                using var masterSecret = masterSecretResult.Value!;
                var sessionResult = DirectRatchetSession.CreateFromX3dhResponder(
                    envelope.RecipientIdentityId,
                    localDeviceId,
                    envelope.SenderIdentityId,
                    envelope.SenderDeviceId,
                    receiverIdentityPub,
                    envelope.SenderIdentityKey,
                    masterSecret,
                    envelope.SenderEphemeralKey,
                    _cryptoEngine);

                if (!sessionResult.IsSuccess)
                {
                    return DomainResult.Failure(sessionResult.Error!);
                }

                var session = sessionResult.Value!;

                if (envelope.EncryptedPayload.Length > 0)
                {
                    var decryptResult = DecryptInnerHandshakePayload(
                        session, receiverIdentityPub, channelId, envelope);
                    if (decryptResult.IsFailure)
                    {
                        session.Zeroize();
                        return DomainResult.Failure(decryptResult.Error);
                    }

                    decryptedToDispatch = decryptResult.Value;
                }

                // Post-AEAD commit — only now, with the handshake cryptographically
                // verified, may anything record or consume. The identity-key pin comes
                // first: post-AEAD so a forged claimed key is never written to the pin
                // store, pre-commit so a KeyMismatch consumes no pre-keys and commits no
                // session.
                var keyPinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
                    envelope.RecipientIdentityId,
                    envelope.SenderIdentityId,
                    envelope.SenderIdentityKey,
                    _timeProvider.UtcNow,
                    IdentityTrustDirection.Receiving,
                    ct).ConfigureAwait(false);
                if (keyPinOutcome == IdentityPinOutcome.KeyMismatch)
                {
                    session.Zeroize();
                    return DomainResult.Failure(new DomainError(
                        "IDENTITY_KEY_MISMATCH", "Sender identity key does not match pinned identity key."));
                }
                if (keyPinOutcome == IdentityPinOutcome.KeyRotatedNeedsApproval)
                {
                    await _eventPublisher.PublishAsync(new PeerIdentityKeyChangedEvent(
                        envelope.RecipientIdentityId, envelope.SenderIdentityId, _timeProvider.UtcNow), ct).ConfigureAwait(false);
                }

                // 1. Volatile replay filter — needed only for OPK-less invitations, which
                //    have no single-use token; OPK-carrying invites are already single-use
                //    via atomic consumption. Running it after AEAD means a corrupted first
                //    delivery never burns the retry path.
                if (envelope.OneTimePreKeyId == null &&
                    !_replayFilter.TryRecordAndValidate(
                        envelope.SenderIdentityId,
                        envelope.SenderEphemeralKey,
                        envelope.ReceivedAtUtc))
                {
                    session.Zeroize();
                    return DomainResult.Failure(new DomainError(
                        "HANDSHAKE_REPLAY_DETECTED", "Handshake invitation contains duplicate or replayed ephemeral key."));
                }

                // 2. Durable replay gate — survives restarts, unlike the volatile filter.
                var recorded = await _preKeyStore.TryRecordPreKeyHandshakeUsedAsync(
                    envelope.RecipientIdentityId,
                    localDeviceId,
                    envelope.PqPreKeyId,
                    new SignedPreKeyId(envelope.SignedPreKeyId),
                    envelope.SenderEphemeralKey,
                    _timeProvider.UtcNow,
                    ct).ConfigureAwait(false);
                if (!recorded)
                {
                    session.Zeroize();
                    return DomainResult.Failure(new DomainError(
                        "HANDSHAKE_REPLAY_DETECTED", "Handshake invitation contains duplicate or replayed ephemeral key."));
                }

                // 3. Consume the pre-keys the verified handshake referenced — fail closed
                //    when a concurrent handshake consumed one between read and commit,
                //    never commit a session built on a pre-key another initiation spent.
                if (envelope.OneTimePreKeyId.HasValue)
                {
                    var consumedOpk = await _preKeyStore.TryConsumeOneTimePreKeyPrivateAsync(
                        envelope.RecipientIdentityId, localDeviceId, envelope.OneTimePreKeyId.Value, ct).ConfigureAwait(false);
                    if (consumedOpk == null)
                    {
                        session.Zeroize();
                        return DomainResult.Failure(new DomainError(
                            "PREKEY_ALREADY_CONSUMED",
                            "One-time pre-key was consumed by a concurrent handshake before commit."));
                    }
                    consumedOpk.Dispose();
                }

                if (!storedPqKey.IsLastResort)
                {
                    var consumedPq = await _preKeyStore.TryConsumePqOneTimePreKeyAsync(
                        envelope.RecipientIdentityId, localDeviceId, envelope.PqPreKeyId, ct).ConfigureAwait(false);
                    if (consumedPq == null)
                    {
                        session.Zeroize();
                        return DomainResult.Failure(new DomainError(
                            "PREKEY_ALREADY_CONSUMED",
                            "PQ one-time pre-key was consumed by a concurrent handshake before commit."));
                    }
                    consumedPq.PrivateKey.Dispose();
                }

                var placement = record.DecidePeerInitiationPlacement(envelope.SenderEphemeralKey, envelope.SenderIdentityKey);
                record.CommitPeerInitiation(session, placement);
                if (placement == NewSessionPlacement.Archived && decryptedToDispatch != null)
                {
                    // The authenticated 0-RTT payload was a receive on what just landed in the
                    // archive — tahini counts it toward the direction-change deadlock breaker.
                    record.OnReceiveInactive(session);
                }
                await _sessionRepo.SaveRecordAsync(record, ct).ConfigureAwait(false);
                await _deviceRegistrationStore.UpsertAsync(
                    envelope.RecipientIdentityId, envelope.SenderIdentityId, envelope.RelayIdentityId.Value,
                    envelope.SenderDeviceId, envelope.SenderRegistrationId, ct).ConfigureAwait(false);
                // Archived = simultaneous-initiation loss: our in-flight initiation activates the peer instead — no share-back.
                committedFreshPeerInitiation = placement == NewSessionPlacement.Active;
            }
        }

        // Channel/contact activation runs only after X3DH/PQXDH succeeded, the session is
        // committed, and any piggybacked AEAD ciphertext authenticated — an envelope with a
        // valid X3DH header but corrupted initial ciphertext must not activate either one.
        if (!isGroupCoMemberOnly && !envelope.GroupChannelId.HasValue)
        {
            if (envelope.RelayEndpoint != null)
            {
                var channel = await _channelRepo.GetDirectByIdAsync(channelId, ct);
                var isNew = channel == null;
                if (isNew)
                {
                    var channelResult = DirectChannel.Create(
                        channelId,
                        envelope.RecipientIdentityId,
                        envelope.SenderIdentityId,
                        _timeProvider,
                        DirectChannelStatus.Active,
                        envelope.RelayEndpoint,
                        envelope.RelayIdentityId);
                    if (!channelResult.IsSuccess)
                    {
                        return DomainResult.Failure(channelResult.Error!);
                    }

                    channel = channelResult.Value!;
                }
                else if (channel!.Status != DirectChannelStatus.Active)
                {
                    var activateResult = channel.Activate(_timeProvider, envelope.RelayEndpoint, envelope.RelayIdentityId);
                    if (!activateResult.IsSuccess)
                    {
                        return DomainResult.Failure(activateResult.Error!);
                    }
                }

                if (isNew || channel.Status == DirectChannelStatus.Active)
                {
                    await _channelRepo.SaveDirectAsync(channel, ct);

                    try
                    {
                        foreach (var domainEvt in channel.DomainEvents)
                        {
                            var appEvt = domainEvt.ToApplicationEvent();
                            if (appEvt != null)
                            {
                                await _eventPublisher.PublishAsync(appEvt, ct);
                            }
                        }
                    }
                    finally
                    {
                        channel.ClearDomainEvents();
                    }
                }
            }

            // X3DH/PQXDH authentication of the peer's PreKey handshake proves mutual
            // participation (Signal PreKeySignalMessage parity): promote the outbound
            // contact even without relay provenance or a piggybacked payload.
            var contact = await _contactRepo.GetByPeerIdAsync(envelope.RecipientIdentityId, envelope.SenderIdentityId, ct).ConfigureAwait(false);
            if (contact is { State: ContactState.PendingOutbound })
            {
                var markResult = contact.MarkOutboundAccepted(_timeProvider);
                if (markResult.IsSuccess)
                {
                    await _contactRepo.SaveAsync(contact, ct).ConfigureAwait(false);

                    try
                    {
                        foreach (var domainEvt in contact.DomainEvents)
                        {
                            var appEvt = domainEvt.ToApplicationEvent();
                            if (appEvt != null)
                            {
                                await _eventPublisher.PublishAsync(appEvt, ct).ConfigureAwait(false);
                            }
                        }
                    }
                    finally
                    {
                        contact.ClearDomainEvents();
                    }
                }
            }
        }

        if (decryptedToDispatch is { Length: > 0 })
        {
            byte[] unpadded;
            try
            {
                unpadded = PayloadPadding.RemovePadding(decryptedToDispatch).ToArray();
            }
            catch (Exception)
            {
                unpadded = (byte[])decryptedToDispatch.Clone();
            }

            try
            {
                if (unpadded.Length > 0)
                {
                    var appId = new AppId(unpadded[0]);
                    dispatchedAppId = appId;
                    var appPayload = unpadded.AsMemory(1);
                    var appContext = new InboundPayloadContext(
                        channelId,
                        envelope.RecipientIdentityId,
                        envelope.SenderIdentityId,
                        envelope.SenderDeviceId,
                        appId,
                        appPayload,
                        envelope.ReceivedAtUtc);

                    IAppIngressFilter? appFilter = _appRouter.ResolveFilter(appId);
                    if (appFilter != null)
                    {
                        var decision = await appFilter.EvaluateAsync(appContext, ct).ConfigureAwait(false);
                        if (decision == IngressDecision.DiscardSilently)
                        {
                            return DomainResult.Success();
                        }
                    }

                    if (appId == AppId.SystemControl)
                    {
                        var distResult = await _groupKeyDistributionService.ProcessInboundDistributionAsync(appContext, ct).ConfigureAwait(false);
                        if (distResult.IsFailure)
                        {
                            return distResult;
                        }
                    }
                    else
                    {
                        var handlerResult = _appRouter.Resolve(appId);
                        if (handlerResult.IsSuccess)
                        {
                            var handleResult = await handlerResult.Value!.HandleInboundAsync(appContext, ct);
                            if (handleResult.IsFailure)
                            {
                                return handleResult;
                            }
                        }
                    }
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(decryptedToDispatch);
                CryptographicOperations.ZeroMemory(unpadded);
            }
        }

        // SessionGreeting initiations are session-healing re-initiations, not genuine
        // reconnects — share-backing them is a silent liveness oracle and heals nothing.
        if (committedFreshPeerInitiation &&
            provenance == InvitationProvenance.LiveDrain &&
            !isGroupCoMemberOnly &&
            !envelope.GroupChannelId.HasValue &&
            dispatchedAppId is { } greetingAppId &&
            greetingAppId != AppId.SessionGreeting)
        {
            await TryShareBackAsync(envelope, pairwiseScopedId, ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    /// <summary>
    /// Sends the responder's initial-payload share-back (e.g. ProfileCapability carrying the
    /// profile key + delivery token) on the just-installed session — the same payload
    /// InboundConnectionWorkflow.AcceptRequestAsync sends after approval. Non-fatal: a lost
    /// share-back degrades to the initiator staying pending, never a new failure mode.
    /// </summary>
    private async Task TryShareBackAsync(
        InboundHandshakeEnvelope envelope,
        ChannelId channelId,
        CancellationToken ct)
    {
        try
        {
            var initialPayload = await _initialPayloadProvider
                .CreateInitialPayloadAsync(envelope.RecipientIdentityId, channelId, ct).ConfigureAwait(false);
            if (!initialPayload.HasValue)
            {
                return;
            }

            if (!_shareBackRateLimiter.TryAcquire(envelope.RecipientIdentityId, envelope.SenderIdentityId))
            {
                return;
            }

            var sendRes = await _payloadSender.SendPairwisePayloadAsync(
                new OutboundPayloadContext(
                    channelId,
                    envelope.RecipientIdentityId,
                    envelope.SenderIdentityId,
                    envelope.SenderDeviceId,
                    initialPayload.Value.AppId,
                    initialPayload.Value.Payload,
                    DeliveryRoute.RelayedOneToOne),
                ct).ConfigureAwait(false);
            if (sendRes.IsFailure)
            {
                _logger.LogWarning(
                    "Share-back after fresh peer initiation from {SenderId} failed: {Code} - {Description}",
                    envelope.SenderIdentityId, sendRes.Error.Code, sendRes.Error.Description);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Non-fatal error sending share-back after fresh peer initiation from {SenderId}.",
                envelope.SenderIdentityId);
        }
    }

    /// <summary>
    /// Unpacks the inner <c>DirectSessionPackageProto</c> inside a PreKey envelope, consumes
    /// the receiving-chain message key on <paramref name="session"/> for the wire header's
    /// (ratchet pub, counter), and AEAD-decrypts under the canonical 104-byte associated
    /// data. Mutates <paramref name="session"/> only through the consumed receiving chain —
    /// callers zeroize a discarded candidate/trial session on failure.
    /// </summary>
    private DomainResult<byte[]> DecryptInnerHandshakePayload(
        DirectRatchetSession session,
        IdentityKey responderIdentityKey,
        ChannelId channelId,
        InboundHandshakeEnvelope envelope)
    {
        var innerResult = _wirePacker.UnpackDirectRatchetMessage(
            channelId,
            envelope.RecipientIdentityId,
            envelope.SenderIdentityId,
            envelope.SenderDeviceId,
            envelope.EncryptedPayload,
            envelope.ReceivedAtUtc);
        if (innerResult.IsFailure || innerResult.Value == null)
        {
            return DomainResult<byte[]>.Failure(new DomainError(
                "HANDSHAKE_DECRYPT_FAILED", innerResult.Error.Description));
        }

        var inner = innerResult.Value;
        var stepResult = session.ConsumeReceivingKey(
            inner.Header.EphemeralPublicKey, inner.Header.Counter, _cryptoEngine);
        if (!stepResult.IsSuccess)
        {
            return DomainResult<byte[]>.Failure(stepResult.Error);
        }

        var messageKey = stepResult.Value;
        try
        {
            using var expanded = messageKey.Expand(inner.Header.Counter);
            return DomainResult<byte[]>.Success(_cryptoEngine.DecryptAesGcm(
                expanded.CipherKey,
                expanded.Nonce,
                inner.Ciphertext.Span,
                DirectRatchetSession.BuildCanonicalAssociatedData(
                    envelope.SenderIdentityKey, responderIdentityKey, inner.Header)));
        }
        catch (CryptographicException ex)
        {
            return DomainResult<byte[]>.Failure(new DomainError("HANDSHAKE_DECRYPT_FAILED", ex.Message));
        }
        finally
        {
            messageKey.Dispose();
        }
    }
}

