using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Groups;
using Percolator.Application.Ports;
using Percolator.Application.Security;
using Percolator.Application.Services;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Application.Ingress;

public interface IInboundIngressPipeline
{
    ValueTask<DomainResult> ProcessInboundAsync(InboundEnvelope envelope, CancellationToken ct = default);
}

public sealed class InboundIngressPipeline : IInboundIngressPipeline
{
    public const int MaxPayloadBytes = 64 * 1024; // 64 KB cap

    private readonly IIngressFilterService _filterService;
    private readonly IRatchetSessionRepository _sessionRepository;
    private readonly ISignalGroupCipher _signalGroupCipher;
    private readonly IHandshakeResponder _handshakeResponder;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IAppRouter _appRouter;
    private readonly IChannelLockService _channelLockService;
    private readonly IGroupKeyDistributionService _groupKeyDistributionService;
    private readonly IChannelRepository _channelRepository;
    private readonly IPeerContactRepository _contactRepository;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IEventPublisher _eventPublisher;
    private readonly IDecryptionErrorReceiptSender _decryptionErrorReceiptSender;
    private readonly DecryptionErrorReceiptRateLimiter _decryptionErrorReceiptRateLimiter;
    private readonly IRelayAnonymousPreKeyClient _anonymousPreKeyClient;
    private readonly IPeerMailboxRoutingRepository _mailboxRoutingRepository;
    private readonly IHandshakeInitiator _handshakeInitiator;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IPeerDeviceRegistrationStore _deviceRegistrationStore;
    private readonly GroupSendEndorsementCoordinator _endorsementCoordinator;
    private readonly PendingGroupMembershipConfirmer _pendingMembershipConfirmer;
    private readonly IPeerIdentityKeyPinStore _identityKeyPinStore;
    private readonly ILogger<InboundIngressPipeline> _logger;

    public InboundIngressPipeline(
        IIngressFilterService filterService,
        IRatchetSessionRepository sessionRepository,
        ISignalGroupCipher signalGroupCipher,
        IHandshakeResponder handshakeResponder,
        ICryptoEngine cryptoEngine,
        IAppRouter appRouter,
        IChannelLockService channelLockService,
        IGroupKeyDistributionService groupKeyDistributionService,
        IChannelRepository channelRepository,
        IPeerContactRepository contactRepository,
        IDateTimeProvider timeProvider,
        IEventPublisher eventPublisher,
        IDecryptionErrorReceiptSender decryptionErrorReceiptSender,
        DecryptionErrorReceiptRateLimiter decryptionErrorReceiptRateLimiter,
        IRelayAnonymousPreKeyClient anonymousPreKeyClient,
        IPeerMailboxRoutingRepository mailboxRoutingRepository,
        IHandshakeInitiator handshakeInitiator,
        ILocalDeviceContext localDeviceContext,
        IPeerDeviceRegistrationStore deviceRegistrationStore,
        GroupSendEndorsementCoordinator endorsementCoordinator,
        PendingGroupMembershipConfirmer pendingMembershipConfirmer,
        IPeerIdentityKeyPinStore identityKeyPinStore,
        ILogger<InboundIngressPipeline> logger)
    {
        _filterService = filterService ?? throw new ArgumentNullException(nameof(filterService));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _signalGroupCipher = signalGroupCipher ?? throw new ArgumentNullException(nameof(signalGroupCipher));
        _handshakeResponder = handshakeResponder ?? throw new ArgumentNullException(nameof(handshakeResponder));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _appRouter = appRouter ?? throw new ArgumentNullException(nameof(appRouter));
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _groupKeyDistributionService = groupKeyDistributionService ?? throw new ArgumentNullException(nameof(groupKeyDistributionService));
        _channelRepository = channelRepository ?? throw new ArgumentNullException(nameof(channelRepository));
        _contactRepository = contactRepository ?? throw new ArgumentNullException(nameof(contactRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        ArgumentNullException.ThrowIfNull(decryptionErrorReceiptSender);
        ArgumentNullException.ThrowIfNull(decryptionErrorReceiptRateLimiter);
        ArgumentNullException.ThrowIfNull(anonymousPreKeyClient);
        ArgumentNullException.ThrowIfNull(mailboxRoutingRepository);
        ArgumentNullException.ThrowIfNull(handshakeInitiator);
        _decryptionErrorReceiptSender = decryptionErrorReceiptSender;
        _decryptionErrorReceiptRateLimiter = decryptionErrorReceiptRateLimiter;
        _anonymousPreKeyClient = anonymousPreKeyClient;
        _mailboxRoutingRepository = mailboxRoutingRepository;
        _handshakeInitiator = handshakeInitiator;
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _deviceRegistrationStore = deviceRegistrationStore ?? throw new ArgumentNullException(nameof(deviceRegistrationStore));
        _endorsementCoordinator = endorsementCoordinator ?? throw new ArgumentNullException(nameof(endorsementCoordinator));
        _pendingMembershipConfirmer = pendingMembershipConfirmer ?? throw new ArgumentNullException(nameof(pendingMembershipConfirmer));
        _identityKeyPinStore = identityKeyPinStore ?? throw new ArgumentNullException(nameof(identityKeyPinStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask<DomainResult> ProcessInboundAsync(InboundEnvelope envelope, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var certificatePolicy = await ValidateSenderCertificatePolicyAsync(envelope, ct).ConfigureAwait(false);
        if (certificatePolicy.IsFailure)
        {
            return certificatePolicy;
        }

        switch (envelope)
        {
            case InboundHandshakeEnvelope handshake:
                return await _handshakeResponder.ReceiveInvitationAsync(handshake, ct);

            case InboundDecryptionErrorReceiptEnvelope receipt:
                return await ProcessDecryptionErrorReceiptAsync(receipt, ct);

            case InboundDirectEnvelope direct:
                return await ProcessDirectAsync(direct, ct);

            case InboundGroupEnvelope group:
                return await ProcessGroupAsync(group, ct);

            default:
                return DomainResult.Failure(new DomainError(
                    "UNSUPPORTED_ENVELOPE", $"Envelope type {envelope.GetType().Name} is not supported."));
        }
    }

    private async ValueTask<DomainResult> ValidateSenderCertificatePolicyAsync(
        InboundEnvelope envelope,
        CancellationToken ct)
    {
        if (envelope.SenderCertificateIdentityKey == null)
        {
            return DomainResult.Failure(new DomainError(
                "SENDER_CERT_INVALID", "Sealed-sender certificate identity key is missing."));
        }

        var contact = await _contactRepository.GetByPeerIdAsync(
            envelope.RecipientIdentityId,
            envelope.SenderIdentityId,
            ct).ConfigureAwait(false);

        var pinnedKey = contact?.PrimaryPublicKey
            ?? await _identityKeyPinStore.GetPinnedKeyAsync(envelope.RecipientIdentityId, envelope.SenderIdentityId, ct).ConfigureAwait(false);

        if (contact != null)
        {
            if (contact.PrimaryPublicKey == null ||
                !envelope.SenderCertificateIdentityKey.Equals(contact.PrimaryPublicKey))
            {
                return DomainResult.Failure(new DomainError(
                    "SENDER_CERT_INVALID", "Sender certificate identity key does not match the pinned contact identity key."));
            }

            return DomainResult.Success();
        }

        if (pinnedKey != null && !envelope.SenderCertificateIdentityKey.Equals(pinnedKey))
        {
            return DomainResult.Failure(new DomainError(
                "SENDER_CERT_INVALID", "Sender certificate identity key does not match the persisted peer identity key."));
        }

        if (envelope is InboundHandshakeEnvelope handshake &&
            !envelope.SenderCertificateIdentityKey.Equals(handshake.SenderIdentityKey))
        {
            return DomainResult.Failure(new DomainError(
                "SENDER_CERT_INVALID", "Sender certificate identity key does not match the handshake sender identity key."));
        }

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> FailWithDecryptionErrorReceiptAsync(
        InboundEnvelope envelope,
        DomainError error,
        CancellationToken ct)
    {
        await TryEmitDecryptionErrorReceiptAsync(envelope, ct).ConfigureAwait(false);
        return DomainResult.Failure(error);
    }

    private async Task TryEmitDecryptionErrorReceiptAsync(InboundEnvelope envelope, CancellationToken ct)
    {
        try
        {
            if (!await IsReceiptEmissionAuthorizedAsync(envelope, ct).ConfigureAwait(false))
            {
                return;
            }

            var endpoint = await ResolveChannelRelayEndpointAsync(envelope, ct).ConfigureAwait(false);
            if (endpoint == null)
            {
                return;
            }

            if (!_decryptionErrorReceiptRateLimiter.TryAcquire(envelope.SenderIdentityId, envelope.ChannelId))
            {
                return;
            }

            var timestampUnixMs = envelope.ReceivedAtUtc.ToUnixTimeMilliseconds();
            var contentHint = envelope.ContentHint != DecryptionErrorContentHint.Default
                ? envelope.ContentHint
                : envelope is InboundGroupEnvelope
                    ? DecryptionErrorContentHint.Implicit
                    : DecryptionErrorContentHint.Resendable;
            var receipt = new DecryptionErrorReceipt(
                envelope.SenderIdentityId,
                envelope.SenderDeviceId,
                timestampUnixMs < 0 ? 0UL : (ulong)timestampUnixMs,
                contentHint);

            // Best-effort control traffic: receipt transport failure must never alter ingress.
            _ = await _decryptionErrorReceiptSender.SendReceiptAsync(
                endpoint,
                envelope.SenderIdentityId,
                envelope.SenderDeviceId,
                envelope.ChannelId,
                receipt,
                ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best-effort control traffic is intentionally non-fatal.
        }
    }

    private async Task<bool> IsReceiptEmissionAuthorizedAsync(InboundEnvelope envelope, CancellationToken ct)
    {
        var contact = await _contactRepository.GetByPeerIdAsync(
            envelope.RecipientIdentityId,
            envelope.SenderIdentityId,
            ct).ConfigureAwait(false);

        if (contact?.TrustLevel == PeerTrustLevel.Blocked)
        {
            return false;
        }

        if (envelope is InboundGroupEnvelope)
        {
            var group = await _channelRepository.GetGroupByIdAsync(envelope.ChannelId, ct).ConfigureAwait(false);
            return group != null &&
                group.ActiveMembers.Any(m => m.Id == envelope.RecipientIdentityId) &&
                group.ActiveMembers.Any(m => m.Id == envelope.SenderIdentityId);
        }

        // Only established relationships may probe liveness via receipts;
        // PendingApproval/Rejected contacts fall through to the shared-group
        // co-member check, matching the responder's co-member carve-out.
        if (contact != null &&
            contact.State is ContactState.Active or ContactState.PendingOutbound)
        {
            return true;
        }

        var sharedGroup = await _channelRepository.GetGroupByIdAsync(envelope.ChannelId, ct).ConfigureAwait(false);
        return sharedGroup != null &&
            sharedGroup.ActiveMembers.Any(m => m.Id == envelope.RecipientIdentityId) &&
            sharedGroup.ActiveMembers.Any(m => m.Id == envelope.SenderIdentityId);
    }

    private async Task<RelayEndpoint?> ResolveChannelRelayEndpointAsync(InboundEnvelope envelope, CancellationToken ct)
    {
        var directChannel = await _channelRepository.GetDirectByIdAsync(envelope.ChannelId, ct).ConfigureAwait(false);
        if (directChannel?.RelayEndpoint != null)
        {
            return directChannel.RelayEndpoint;
        }

        var groupChannel = await _channelRepository.GetGroupByIdAsync(envelope.ChannelId, ct).ConfigureAwait(false);
        return groupChannel?.RelayEndpoint;
    }

    private async Task<PublicIdentityId?> ResolveChannelRelayIdentityAsync(InboundEnvelope envelope, CancellationToken ct)
    {
        var directChannel = await _channelRepository.GetDirectByIdAsync(envelope.ChannelId, ct).ConfigureAwait(false);
        if (directChannel?.RelayIdentityId != null)
        {
            return directChannel.RelayIdentityId;
        }

        var groupChannel = await _channelRepository.GetGroupByIdAsync(envelope.ChannelId, ct).ConfigureAwait(false);
        return groupChannel?.RelayIdentityId;
    }

    private async ValueTask<DomainResult> ProcessDecryptionErrorReceiptAsync(
        InboundDecryptionErrorReceiptEnvelope envelope,
        CancellationToken ct)
    {
        var contact = await _contactRepository.GetByPeerIdAsync(
            envelope.RecipientIdentityId,
            envelope.SenderIdentityId,
            ct).ConfigureAwait(false);

        if (contact?.TrustLevel == PeerTrustLevel.Blocked)
        {
            return DomainResult.Success();
        }

        var localDeviceId = _localDeviceContext.LocalDeviceId;
        if (envelope.Receipt.OriginalSenderId != envelope.RecipientIdentityId ||
            envelope.Receipt.OriginalSenderDeviceId != localDeviceId)
        {
            return DomainResult.Success();
        }

        if (envelope.Receipt.ContentHint == DecryptionErrorContentHint.Implicit)
        {
            var group = await _channelRepository.GetGroupByIdAsync(envelope.ChannelId, ct).ConfigureAwait(false);
            if (group == null || !group.ActiveMembers.Any(m => m.Id == envelope.SenderIdentityId))
            {
                return DomainResult.Success();
            }

            return await _groupKeyDistributionService.RedistributeSenderKeyAsync(
                envelope.ChannelId,
                envelope.RecipientIdentityId,
                envelope.SenderIdentityId,
                envelope.SenderDeviceId,
                ct).ConfigureAwait(false);
        }

        if (envelope.Receipt.ContentHint == DecryptionErrorContentHint.Resendable)
        {
            var pinnedKey = contact?.PrimaryPublicKey
                ?? await _identityKeyPinStore.GetPinnedKeyAsync(envelope.RecipientIdentityId, envelope.SenderIdentityId, ct).ConfigureAwait(false);
            if (pinnedKey == null)
            {
                return DomainResult.Success();
            }

            return await RecoverResendableSessionAsync(
                envelope,
                pinnedKey,
                localDeviceId,
                ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> RecoverResendableSessionAsync(
        InboundDecryptionErrorReceiptEnvelope envelope,
        IdentityKey pinnedKey,
        DeviceId localDeviceId,
        CancellationToken ct)
    {
        // Provenance-first resolution: trusted drain endpoint, then persisted channel
        // metadata, then the canonical fallback (isolated unit tests only).
        var endpoint = envelope.RelayEndpoint
            ?? await ResolveChannelRelayEndpointAsync(envelope, ct).ConfigureAwait(false)
            ?? RelayEndpointFallback.Canonical;
        var relayIdentityId = envelope.RelayIdentityId
            ?? await ResolveChannelRelayIdentityAsync(envelope, ct).ConfigureAwait(false);

        if (!relayIdentityId.HasValue)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_IDENTITY", "Cannot re-initiate session: no relay identity resolvable for the channel."));
        }

        var pairwiseLockId = ChannelId.DeterministicForDirect(envelope.RecipientIdentityId, envelope.SenderIdentityId, relayIdentityId.Value);
        using (await _channelLockService.AcquireLockAsync(pairwiseLockId, ct).ConfigureAwait(false))
        {
            // Archive (not delete) the active session: in-flight packets encrypted under the
            // old session must still decrypt until the peer's fresh handshake completes.
            var record = await _sessionRepository.GetRecordAsync(
                envelope.RecipientIdentityId,
                localDeviceId,
                envelope.SenderIdentityId,
                envelope.SenderDeviceId,
                relayIdentityId.Value,
                ct).ConfigureAwait(false);
            if (record != null)
            {
                record.ArchiveCurrentActiveSession();
                await _sessionRepository.SaveRecordAsync(record, ct).ConfigureAwait(false);
            }
        }

        var route = await _mailboxRoutingRepository.GetRouteForExchangeAsync(
            envelope.RecipientIdentityId,
            envelope.SenderIdentityId,
            relayIdentityId.Value,
            _timeProvider.UtcNow,
            ct).ConfigureAwait(false);

        GroupSendFullTokenBytes? singleMemberGroupToken = null;
        if (route?.DeliveryToken == null)
        {
            var gse = await _endorsementCoordinator.BuildSingleMemberTokenAsync(
                envelope.ChannelId, envelope.RecipientIdentityId, envelope.SenderIdentityId, ct).ConfigureAwait(false);
            if (gse.IsSuccess)
            {
                singleMemberGroupToken = gse.Value;
            }
        }

        var fetch = await _anonymousPreKeyClient.FetchPreKeyBundleAnonymousAsync(
            endpoint,
            envelope.SenderIdentityId,
            envelope.SenderDeviceId,
            route?.DeliveryToken,
            singleMemberGroupToken,
            ct).ConfigureAwait(false);
        if (fetch.IsFailure)
        {
            return DomainResult.Failure(fetch.Error!);
        }

        var bundle = fetch.Value!;
        if (bundle.DeviceId != envelope.SenderDeviceId ||
            !bundle.IdentityKey.Equals(pinnedKey) ||
            !_cryptoEngine.VerifyEd25519Signature(
                pinnedKey,
                bundle.SignedPreKey.Span,
                bundle.SignedPreKeySignature.Span) ||
            !_cryptoEngine.VerifyEd25519Signature(
                pinnedKey,
                bundle.PqPreKeyPublic.Span,
                bundle.PqPreKeySignature.Span))
        {
            return DomainResult.Failure(new DomainError(
                "RECOVERY_BUNDLE_INVALID", "Fresh pre-key bundle failed pinned identity, device, or signature validation."));
        }

        var handshake = await _handshakeInitiator.InitiateHandshakeAsync(
            envelope.RecipientIdentityId,
            localDeviceId,
            envelope.SenderIdentityId,
            endpoint,
            relayIdentityId.Value,
            bundle,
            ct: ct).ConfigureAwait(false);

        return handshake.IsFailure
            ? DomainResult.Failure(handshake.Error!)
            : DomainResult.Success();
    }

    private async ValueTask<DomainResult> ProcessDirectAsync(InboundDirectEnvelope direct, CancellationToken ct)
    {
        // Phase 1: Size & Sanity Validation
        if (direct.Ciphertext.Length > MaxPayloadBytes)
        {
            return DomainResult.Failure(new DomainError(
                "PAYLOAD_TOO_LARGE", $"Ciphertext size {direct.Ciphertext.Length} exceeds maximum {MaxPayloadBytes} bytes."));
        }

        // Phase 2: Ingress Filter
        var filterResult = await _filterService.CheckIngressAllowedAsync(
            direct.RecipientIdentityId, direct.SenderIdentityId, ct);
        if (!filterResult.IsSuccess)
        {
            return filterResult;
        }

        byte[] plaintext = null!;

        // Phase 3: Cryptography (Ratchet step & AES-GCM AD verification under per-relay pairwise lock).
        // Provenance-first resolution: trusted drain endpoint, then persisted channel
        // metadata, then the canonical fallback (isolated unit tests only).
        var effectiveEndpoint = direct.RelayEndpoint
            ?? await ResolveChannelRelayEndpointAsync(direct, ct).ConfigureAwait(false)
            ?? RelayEndpointFallback.Canonical;
        var effectiveRelayIdentityId = direct.RelayIdentityId
            ?? await ResolveChannelRelayIdentityAsync(direct, ct).ConfigureAwait(false);
        if (!effectiveRelayIdentityId.HasValue)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_IDENTITY", "No relay identity resolvable for this direct envelope."));
        }
        var pairwiseLockId = ChannelId.DeterministicForDirect(direct.RecipientIdentityId, direct.SenderIdentityId, effectiveRelayIdentityId.Value);
        DomainError? decryptionFailure = null;
        using (await _channelLockService.AcquireLockAsync(pairwiseLockId, ct).ConfigureAwait(false))
        {
            var recipientDeviceId = direct.RecipientDeviceId ?? _localDeviceContext.LocalDeviceId;
            var record = await _sessionRepository.GetRecordAsync(
                direct.RecipientIdentityId, recipientDeviceId, direct.SenderIdentityId, direct.SenderDeviceId, effectiveRelayIdentityId.Value, ct);
            if (record == null)
            {
                decryptionFailure = new DomainError("SESSION_NOT_FOUND", "No active ratchet session exists for sender.");
            }
            else
            {
            // Trial-decrypt cloned candidates [active, ..archived] so no stored session is
            // mutated unless the 104-byte AEAD verifies (libsignal message decryption).
            var decrypted = false;
            foreach (var candidate in record.GetSessionCandidates())
            {
                var clone = candidate.Session.Clone();
                var mkResult = clone.ConsumeReceivingKey(direct.Header.EphemeralPublicKey, direct.Header.Counter, _cryptoEngine);
                if (mkResult.IsFailure && mkResult.Error.Code == "RECEIVER_CHAIN_NOT_FOUND")
                {
                    var dhResult = clone.StepDhRatchet(direct.Header.EphemeralPublicKey, _cryptoEngine);
                    if (dhResult.IsSuccess)
                    {
                        mkResult = clone.ConsumeReceivingKey(direct.Header.EphemeralPublicKey, direct.Header.Counter, _cryptoEngine);
                    }
                }

                if (mkResult.IsFailure)
                {
                    clone.Dispose();
                    if (mkResult.Error.Code == "DUPLICATE_MESSAGE")
                    {
                        // Already consumed this message — silently suppress (no receipt).
                        return DomainResult.Success();
                    }

                    continue;
                }

                try
                {
                    using var expanded = mkResult.Value.Expand(direct.Header.Counter);
                    plaintext = _cryptoEngine.DecryptAesGcm(
                        expanded.CipherKey,
                        expanded.Nonce,
                        direct.Ciphertext.Span,
                        DirectRatchetSession.BuildCanonicalAssociatedData(
                            clone.RemoteIdentityKey, clone.LocalIdentityKey, direct.Header));
                    mkResult.Value.Dispose();
                }
                catch (CryptographicException)
                {
                    mkResult.Value.Dispose();
                    clone.Dispose();
                    continue;
                }

                if (candidate.IsActive)
                {
                    record.ReplaceActiveSession(clone);
                    record.OnReceiveActive();
                }
                else
                {
                    record.ReplaceArchivedSession(candidate.ArchivedIndex, clone);
                    record.OnReceiveInactive(clone);
                }

                decrypted = true;
                break;
            }

            if (!decrypted)
            {
                decryptionFailure = new DomainError("DECRYPTION_FAILED", "Associated Data or ciphertext authentication failed on all session candidates.");
            }
            else
            {
                await _sessionRepository.SaveRecordAsync(record, ct);
            }
            }
        }

        if (decryptionFailure != null)
        {
            return await FailWithDecryptionErrorReceiptAsync(direct, decryptionFailure.Value, ct).ConfigureAwait(false);
        }

        // Cryptographic turn activation: receiving an authenticated Double Ratchet message
        // proves the remote peer decrypted our X3DH initiation and established the session.
        // Activate any pending outbound channel and contact idempotently.
        await TryActivatePendingOutboundChannelAndContactAsync(
            direct.RecipientIdentityId,
            direct.SenderIdentityId,
            direct.ChannelId,
            ct).ConfigureAwait(false);

        return await DispatchPlaintextAsync(direct.ChannelId, direct.RecipientIdentityId, direct.SenderIdentityId, direct.SenderDeviceId, plaintext, direct.ReceivedAtUtc, ct);
    }

    private async Task TryActivatePendingOutboundChannelAndContactAsync(
        PublicIdentityId recipientId,
        PublicIdentityId senderId,
        ChannelId channelId,
        CancellationToken ct)
    {
        try
        {
            var channel = await _channelRepository.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false)
                ?? await _channelRepository.GetDirectByPeerAsync(recipientId, senderId, ct).ConfigureAwait(false);

            if (channel != null && channel.Status != DirectChannelStatus.Active)
            {
                channel.Activate(_timeProvider);
                await _channelRepository.SaveDirectAsync(channel, ct).ConfigureAwait(false);

                try
                {
                    foreach (var domainEvt in channel.DomainEvents)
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
                    channel.ClearDomainEvents();
                }
            }

            var contact = await _contactRepository.GetByPeerIdAsync(recipientId, senderId, ct).ConfigureAwait(false);
            if (contact != null && contact.State == ContactState.PendingOutbound)
            {
                contact.MarkOutboundAccepted(_timeProvider);
                await _contactRepository.SaveAsync(contact, ct).ConfigureAwait(false);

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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Non-fatal: Ingress message dispatch proceeds even if activation check encounters an issue
        }
    }

    private async ValueTask<DomainResult> ProcessGroupAsync(InboundGroupEnvelope group, CancellationToken ct)
    {
        // Phase 1: Size & Sanity Validation
        if (group.SenderKeyMessage.Length > MaxPayloadBytes)
        {
            return DomainResult.Failure(new DomainError(
                "PAYLOAD_TOO_LARGE", $"Sender key message size {group.SenderKeyMessage.Length} exceeds maximum {MaxPayloadBytes} bytes."));
        }

        // Phase 2: Ingress Filter
        var filterResult = await _filterService.CheckIngressAllowedAsync(
            group.RecipientIdentityId, group.AuthorIdentityId, ct);
        if (!filterResult.IsSuccess)
        {
            return filterResult;
        }

        // Phase 2b: Active Group Membership & Pinned Key Verification BEFORE Sender Key decryption
        // (Signal MessageContentProcessor order — prevents evicted/non-member senders from mutating ratchet state).
        var groupChannel = await _channelRepository.GetGroupByIdAsync(group.ChannelId, ct).ConfigureAwait(false);
        if (groupChannel != null &&
            groupChannel.ActiveMembers.Any(m => m.Id == group.RecipientIdentityId) &&
            !groupChannel.ActiveMembers.Any(m => m.Id == group.AuthorIdentityId) &&
            groupChannel.PendingMembers.Any(m => m.Id == group.AuthorIdentityId))
        {
            await _pendingMembershipConfirmer.TryConfirmActiveMembershipAsync(
                group.ChannelId, group.RecipientIdentityId, group.AuthorIdentityId, ct).ConfigureAwait(false);
            groupChannel = await _channelRepository.GetGroupByIdAsync(group.ChannelId, ct).ConfigureAwait(false);
        }

        if (groupChannel == null ||
            !groupChannel.ActiveMembers.Any(m => m.Id == group.RecipientIdentityId) ||
            !groupChannel.ActiveMembers.Any(m => m.Id == group.AuthorIdentityId))
        {
            return DomainResult.Failure(new DomainError(
                DomainErrorCodes.UnauthorizedGroup,
                "Sender or recipient is not an active member of this group."));
        }

        byte[] plaintext;

        // Phase 3: Native Sender Key cryptography under channel lock
        using (await _channelLockService.AcquireLockAsync(group.ChannelId, ct).ConfigureAwait(false))
        {
            var decryptResult = await _signalGroupCipher.DecryptGroupMessageAsync(
                group.ChannelId,
                group.AuthorIdentityId,
                group.AuthorDeviceId,
                group.SenderKeyMessage,
                ct).ConfigureAwait(false);
            if (decryptResult.IsFailure)
            {
                return await FailWithDecryptionErrorReceiptAsync(group, decryptResult.Error!, ct).ConfigureAwait(false);
            }

            plaintext = decryptResult.Value!;
        }

        return await DispatchPlaintextAsync(group.ChannelId, group.RecipientIdentityId, group.AuthorIdentityId, group.AuthorDeviceId, plaintext, group.ReceivedAtUtc, ct);
    }

    private async ValueTask<DomainResult> DispatchPlaintextAsync(
        ChannelId channelId,
        PublicIdentityId recipientId,
        PublicIdentityId senderId,
        Domain.Identities.ValueObjects.DeviceId senderDeviceId,
        byte[] plaintext,
        DateTimeOffset receivedAtUtc,
        CancellationToken ct)
    {
        if (plaintext.Length == 0)
        {
            return DomainResult.Failure(new DomainError("EMPTY_INNER_PAYLOAD", "Decrypted payload contains 0 bytes."));
        }

        byte[] unpadded;
        try
        {
            unpadded = PayloadPadding.RemovePadding(plaintext).ToArray();
        }
        catch (Exception)
        {
            unpadded = (byte[])plaintext.Clone();
        }

        try
        {
            if (unpadded.Length == 0)
            {
                return DomainResult.Failure(new DomainError("EMPTY_INNER_PAYLOAD", "Payload after unpadding contains 0 bytes."));
            }

            var appId = new AppId(unpadded[0]);
            var appPayload = unpadded.AsMemory(1);

            var appContext = new InboundPayloadContext(
                channelId,
                recipientId,
                senderId,
                senderDeviceId,
                appId,
                appPayload,
                receivedAtUtc);

            // Phase 4a: App-Level Ingress Pre-Filter (Pre-Deserialization Kill Switch & Blocklist)
            IAppIngressFilter? appFilter = _appRouter.ResolveFilter(appId);
            if (appFilter != null)
            {
                IngressDecision decision = await appFilter.EvaluateAsync(appContext, ct);
                if (decision == IngressDecision.DiscardSilently)
                {
                    return DomainResult.Success();
                }
            }

            // Phase 4b: Route SystemControl messages (such as SenderKeyDistribution) or App Payload Handlers
            if (appId == AppId.SystemControl)
            {
                return await _groupKeyDistributionService.ProcessInboundDistributionAsync(appContext, ct);
            }
            else
            {
                var handlerResult = _appRouter.Resolve(appId);
                if (!handlerResult.IsSuccess)
                {
                    return DomainResult.Failure(handlerResult.Error!);
                }

                return await handlerResult.Value!.HandleInboundAsync(appContext, ct);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(unpadded);
        }
    }
}
