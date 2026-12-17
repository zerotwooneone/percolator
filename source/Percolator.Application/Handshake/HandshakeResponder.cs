using System.Security.Cryptography;
using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Application.Profiles;
using Percolator.Application.Security;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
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
        IGroupKeyDistributionService groupKeyDistributionService)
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
    }

    public async ValueTask<DomainResult> ReceiveInvitationAsync(
        InboundHandshakeEnvelope envelope,
        CancellationToken ct = default)
    {
        if (envelope.OneTimePreKeyId == null &&
            !_replayFilter.TryRecordAndValidate(
                envelope.SenderIdentityId,
                envelope.SenderEphemeralKey,
                envelope.ReceivedAtUtc))
        {
            return DomainResult.Failure(new DomainError(
                "HANDSHAKE_REPLAY_DETECTED", "Handshake invitation contains duplicate or replayed ephemeral key."));
        }

        var contact = await _contactRepo.GetByPeerIdAsync(envelope.RecipientIdentityId, envelope.SenderIdentityId, ct);
        if (contact != null && contact.TrustLevel == PeerTrustLevel.Blocked)
        {
            return DomainResult.Failure(new DomainError("CONTACT_BLOCKED", "Sender is blocked."));
        }

        if (contact == null || contact.State == ContactState.PendingApproval)
        {
            if (await IsActiveGroupCoMemberAsync(envelope, ct).ConfigureAwait(false))
            {
                var pinnedKey = await _deviceRegistrationStore.GetIdentityKeyAsync(envelope.SenderIdentityId, ct).ConfigureAwait(false);
                if (pinnedKey != null && !envelope.SenderIdentityKey.Equals(pinnedKey))
                {
                    return DomainResult.Failure(new DomainError(
                        "IDENTITY_KEY_MISMATCH",
                        "Group co-member handshake identity key does not match pinned identity key."));
                }

                return await ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: true, ct).ConfigureAwait(false);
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

        // Active contact (Tofu or Verified) -> derive session
        return await ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: false, ct);
    }

    private async Task<bool> IsActiveGroupCoMemberAsync(InboundHandshakeEnvelope envelope, CancellationToken ct)
    {
        if (envelope.GroupChannelId.HasValue && envelope.GroupChannelId.Value.IsValid)
        {
            var group = await _channelRepo.GetGroupByIdAsync(envelope.GroupChannelId.Value, ct).ConfigureAwait(false);
            return group != null &&
                group.ActiveMembers.Any(m => m.Id == envelope.RecipientIdentityId) &&
                group.ActiveMembers.Any(m => m.Id == envelope.SenderIdentityId);
        }

        var groups = await _channelRepo.GetAllGroupsForOwnerAsync(envelope.RecipientIdentityId, ct).ConfigureAwait(false);
        return groups.Any(g =>
            g.ActiveMembers.Any(m => m.Id == envelope.RecipientIdentityId) &&
            g.ActiveMembers.Any(m => m.Id == envelope.SenderIdentityId));
    }

    public async ValueTask<DomainResult> CompletePendingHandshakeAsync(
        PublicIdentityId recipientId,
        PublicIdentityId senderId,
        CancellationToken ct = default)
    {
        var envelope = await _pendingHandshakeRepo.GetPendingHandshakeAsync(recipientId, senderId, ct);
        if (envelope == null)
        {
            return DomainResult.Failure(new DomainError(
                "PENDING_HANDSHAKE_NOT_FOUND", $"No pending handshake envelope found for sender '{senderId}'."));
        }

        var result = await ProcessActiveInvitationAsync(envelope, isGroupCoMemberOnly: false, ct);
        if (result.IsSuccess)
        {
            await _pendingHandshakeRepo.DeletePendingHandshakeAsync(recipientId, senderId, ct);
        }

        return result;
    }

    private async ValueTask<DomainResult> ProcessActiveInvitationAsync(
        InboundHandshakeEnvelope envelope,
        bool isGroupCoMemberOnly,
        CancellationToken ct)
    {
        var localDeviceId = envelope.RecipientDeviceId ?? _localDeviceContext.LocalDeviceId;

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
            oneTimeKeyPriv = await _preKeyStore.TryConsumeOneTimePreKeyPrivateAsync(
                envelope.RecipientIdentityId, localDeviceId, envelope.OneTimePreKeyId.Value, ct);
        }

        // PQOPK-first lookup: atomically consume the one-time key; fall back to the
        // last-resort PQSPK (retained, never deleted) when the id matches no one-time key.
        var storedPqKey = await _preKeyStore.TryConsumePqOneTimePreKeyAsync(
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
            masterSecret,
            envelope.SenderEphemeralKey,
            _cryptoEngine);

        if (!sessionResult.IsSuccess)
        {
            return DomainResult.Failure(sessionResult.Error!);
        }

        var session = sessionResult.Value!;

        // Responder-side per-exchange channel resolution. X3DH has succeeded at this point,
        // so the sender is cryptographically authenticated; creating/activating the direct
        // channel here does not reintroduce the ingress fabrication removed by SIM-008.
        // RelayEndpoint provenance comes from the node's own trusted drain target, never
        // from a peer-supplied field.
        var channelId = envelope.GroupChannelId.HasValue && envelope.GroupChannelId.Value.IsValid
            ? envelope.GroupChannelId.Value
            : envelope.RelayEndpoint != null
                ? ChannelId.DeterministicForDirect(envelope.RecipientIdentityId, envelope.SenderIdentityId, envelope.RelayEndpoint)
                : ChannelId.DeterministicForDirect(envelope.RecipientIdentityId, envelope.SenderIdentityId);

        if (!isGroupCoMemberOnly && !envelope.GroupChannelId.HasValue && envelope.RelayEndpoint != null)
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
                    envelope.RelayEndpoint);
                if (!channelResult.IsSuccess)
                {
                    return DomainResult.Failure(channelResult.Error!);
                }

                channel = channelResult.Value!;
            }
            else if (channel!.Status != DirectChannelStatus.Active)
            {
                var activateResult = channel.Activate(_timeProvider, envelope.RelayEndpoint);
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

        if (envelope.EncryptedPayload.Length > 0)
        {
            var stepResult = session.StepReceivingChain(_cryptoEngine, 0);
            if (!stepResult.IsSuccess)
            {
                return DomainResult.Failure(stepResult.Error!);
            }

            var (counter, messageKey) = stepResult.Value;
            byte[] decrypted;
            try
            {
                using var expanded = messageKey.Expand(counter);
                decrypted = _cryptoEngine.DecryptAesGcm(
                    expanded.CipherKey,
                    expanded.Nonce,
                    envelope.EncryptedPayload.Span,
                    HandshakeInitiator.BuildAssociatedData(envelope.SenderIdentityKey, receiverIdentityPub, storedPqKey.PublicKey));
            }
            catch (Exception ex)
            {
                messageKey.Dispose();
                return DomainResult.Failure(new DomainError("HANDSHAKE_DECRYPT_FAILED", ex.Message));
            }
            finally
            {
                messageKey.Dispose();
            }

            if (decrypted.Length > 0)
            {
                byte[] unpadded;
                try
                {
                    unpadded = PayloadPadding.RemovePadding(decrypted).ToArray();
                }
                catch (Exception)
                {
                    unpadded = (byte[])decrypted.Clone();
                }

                try
                {
                    if (unpadded.Length > 0)
                    {
                        var appId = new AppId(unpadded[0]);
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
                                await _sessionRepo.SaveSessionAsync(session, ct);
                                await _deviceRegistrationStore.UpsertIdentityKeyAsync(envelope.SenderIdentityId, envelope.SenderIdentityKey, ct).ConfigureAwait(false);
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
                    CryptographicOperations.ZeroMemory(decrypted);
                    CryptographicOperations.ZeroMemory(unpadded);
                }
            }
        }

        await _sessionRepo.SaveSessionAsync(session, ct);
        await _deviceRegistrationStore.UpsertIdentityKeyAsync(envelope.SenderIdentityId, envelope.SenderIdentityKey, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }
}
