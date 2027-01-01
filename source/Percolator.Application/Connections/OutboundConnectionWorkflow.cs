namespace Percolator.Application.Connections;

using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Application.Invitations;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;

public sealed class OutboundConnectionWorkflow : IOutboundConnectionWorkflow
{
    private readonly IRelayDirectory _relayDirectory;
    private readonly IPeerContactRepository _contactRepo;
    private readonly IPreKeyBundleProvider _preKeyProvider;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IPeerMailboxRoutingRepository _routingRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly IInitialHandshakePayloadProvider _initialPayloadProvider;
    private readonly IHandshakeInitiator _handshakeInitiator;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILogger<OutboundConnectionWorkflow> _logger;

    public OutboundConnectionWorkflow(
        IRelayDirectory relayDirectory,
        IPeerContactRepository contactRepo,
        IPreKeyBundleProvider preKeyProvider,
        ICryptoEngine cryptoEngine,
        IPeerMailboxRoutingRepository routingRepo,
        IChannelRepository channelRepo,
        IInitialHandshakePayloadProvider initialPayloadProvider,
        IHandshakeInitiator handshakeInitiator,
        IDateTimeProvider timeProvider,
        ILocalDeviceContext localDeviceContext,
        IEventPublisher eventPublisher,
        ILogger<OutboundConnectionWorkflow> logger)
    {
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _contactRepo = contactRepo ?? throw new ArgumentNullException(nameof(contactRepo));
        _preKeyProvider = preKeyProvider ?? throw new ArgumentNullException(nameof(preKeyProvider));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _routingRepo = routingRepo ?? throw new ArgumentNullException(nameof(routingRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _initialPayloadProvider = initialPayloadProvider ?? throw new ArgumentNullException(nameof(initialPayloadProvider));
        _handshakeInitiator = handshakeInitiator ?? throw new ArgumentNullException(nameof(handshakeInitiator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DomainResult<OutboundConnectionResult>> ConnectAsync(
        PublicIdentityId ownerId,
        PeerInvitationPayload payload,
        TimeSpan probeTimeout,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        // 1. Validate payload.ToDomain() -> PeerInvitation
        var invitationResult = payload.ToDomain();
        if (invitationResult.IsFailure)
        {
            return DomainResult<OutboundConnectionResult>.Failure(invitationResult.Error);
        }
        var invitation = invitationResult.Value;

        // 2. Verify ownerId has an active registered mailbox on invitation.RelayEndpoint via IRelayDirectory
        var relays = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var matchingRelay = relays.FirstOrDefault(r => r.RelayIdentityId == invitation.RelayIdentityId);
        if (matchingRelay == null)
        {
            return DomainResult<OutboundConnectionResult>.Failure(new DomainError(
                "EXCHANGE_NOT_LINKED", $"Owner {ownerId} is not a member of Exchange '{invitation.RelayEndpoint.Value}'."));
        }

        if (matchingRelay.RelaySigningPublicKey is null ||
            !CryptographicOperations.FixedTimeEquals(matchingRelay.RelaySigningPublicKey.Span, invitation.RelaySigningPublicKey.Span))
        {
            return DomainResult<OutboundConnectionResult>.Failure(new DomainError(
                "RELAY_SIGNING_KEY_MISMATCH", "Linked relay's pinned signing key does not match the invitation's relay key."));
        }

        var triadResult = await _relayDirectory.GetMailboxTokensAsync(ownerId, _localDeviceContext.LocalDeviceId, matchingRelay.RelayIdentityId, ct).ConfigureAwait(false);
        if (triadResult.IsFailure)
        {
            return DomainResult<OutboundConnectionResult>.Failure(new DomainError(
                "EXCHANGE_NOT_LINKED", $"Owner {ownerId} has no active mailbox linked on Exchange '{invitation.RelayEndpoint.Value}'."));
        }

        // 3. Re-invitation safety check (_contactRepo.GetByPeerIdAsync(ownerId, invitation.InviterIdentityId, ct))
        var existingContact = await _contactRepo.GetByPeerIdAsync(ownerId, invitation.InviterIdentityId, ct).ConfigureAwait(false);
        if (existingContact != null)
        {
            if (existingContact.TrustLevel == PeerTrustLevel.Blocked)
            {
                return DomainResult<OutboundConnectionResult>.Failure(new DomainError(
                    "CONTACT_BLOCKED", $"Peer {invitation.InviterIdentityId} is blocked."));
            }

            if (existingContact.PrimaryPublicKey != null &&
                !CryptographicOperations.FixedTimeEquals(existingContact.PrimaryPublicKey.Span, invitation.InviterIdentityKey.Span))
            {
                return DomainResult<OutboundConnectionResult>.Failure(new DomainError(
                    "IDENTITY_KEY_CHANGED", $"Peer {invitation.InviterIdentityId} IdentityKey does not match previously pinned key."));
            }
        }

        // 4. Fetch consumable PreKeyBundle via IPreKeyBundleProvider.FetchAuthenticatedAsync bounded by probeTimeout
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (probeTimeout > TimeSpan.Zero)
        {
            cts.CancelAfter(probeTimeout);
        }

        DomainResult<PreKeyBundle> bundleResult;
        try
        {
            bundleResult = await _preKeyProvider.FetchAuthenticatedAsync(
                ownerId,
                invitation.RelayEndpoint,
                invitation.InviterIdentityId,
                deviceId: null,
                cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogInformation("FetchAuthenticatedAsync timed out after {Timeout}. Staging as PendingOffline.", probeTimeout);
            return await PersistPendingOfflineAsync(ownerId, invitation, payload, existingContact, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "FetchAuthenticatedAsync failed with network exception. Staging as PendingOffline.");
            return await PersistPendingOfflineAsync(ownerId, invitation, payload, existingContact, ct).ConfigureAwait(false);
        }

        if (bundleResult.IsFailure)
        {
            if (IsTransientNetworkError(bundleResult.Error))
            {
                _logger.LogInformation("FetchAuthenticatedAsync returned transient error {Error}. Staging as PendingOffline.", bundleResult.Error.Code);
                return await PersistPendingOfflineAsync(ownerId, invitation, payload, existingContact, ct).ConfigureAwait(false);
            }

            return DomainResult<OutboundConnectionResult>.Failure(bundleResult.Error);
        }

        var fetchedBundle = bundleResult.Value;

        // 5. Verify via invitation.VerifyFetchedBundle(fetchedBundle, _cryptoEngine) — abort immediately on mismatch
        var verifyResult = invitation.VerifyFetchedBundle(fetchedBundle, _cryptoEngine);
        if (verifyResult.IsFailure)
        {
            _logger.LogWarning("PreKeyBundle verification failed against pinned invitation: {Error}", verifyResult.Error.Code);
            return DomainResult<OutboundConnectionResult>.Failure(verifyResult.Error);
        }

        // 6. Do not persist a PeerMailboxRoutingCapability yet: the inviter's DeliveryToken (UAK)
        // is unknown until their profile key / capability arrives. Leaving it absent ensures
        // HandshakeInitiator uses the authenticated SendInitialHandshake path (mirroring Signal's
        // authenticated PUT /v1/messages fallback when no Unidentified Access Key is known).

        // 7-8. Persist the outbound intent (PeerContact + PendingAcceptance DirectChannel)
        // only now that the fetched bundle verified against the pinned invitation.
        var persistResult = await PersistOutboundIntentAsync(ownerId, invitation, existingContact, ct).ConfigureAwait(false);
        if (persistResult.IsFailure)
        {
            return DomainResult<OutboundConnectionResult>.Failure(persistResult.Error);
        }

        var channelId = persistResult.Value!.Id;

        // 9. Build initial reply capability payload via IInitialHandshakePayloadProvider
        var initialPayloadTuple = await _initialPayloadProvider.CreateInitialPayloadAsync(ownerId, channelId, ct).ConfigureAwait(false);
        AppId? initialAppId = initialPayloadTuple?.AppId;
        ReadOnlyMemory<byte>? initialPayload = initialPayloadTuple?.Payload;

        // 10. Call IHandshakeInitiator.InitiateHandshakeAsync
        var handshakeResult = await _handshakeInitiator.InitiateHandshakeAsync(
            ownerId,
            _localDeviceContext.LocalDeviceId,
            invitation.InviterIdentityId,
            invitation.RelayEndpoint,
            invitation.RelayIdentityId,
            fetchedBundle,
            initialAppId,
            initialPayload,
            ct: ct).ConfigureAwait(false);

        if (handshakeResult.IsFailure)
        {
            return DomainResult<OutboundConnectionResult>.Failure(handshakeResult.Error);
        }

        // 11. Return Success
        return DomainResult<OutboundConnectionResult>.Success(new OutboundConnectionResult(
            OutboundConnectionStatus.Connected,
            invitation.InviterIdentityId,
            payload,
            RemoteDeviceId: fetchedBundle.DeviceId));
    }

    private async Task<DomainResult<OutboundConnectionResult>> PersistPendingOfflineAsync(
        PublicIdentityId ownerId,
        PeerInvitation invitation,
        PeerInvitationPayload payload,
        PeerContact? existingContact,
        CancellationToken ct)
    {
        var persistResult = await PersistOutboundIntentAsync(ownerId, invitation, existingContact, ct).ConfigureAwait(false);
        if (persistResult.IsFailure)
        {
            return DomainResult<OutboundConnectionResult>.Failure(persistResult.Error);
        }

        return DomainResult<OutboundConnectionResult>.Success(new OutboundConnectionResult(
            OutboundConnectionStatus.PendingOffline,
            invitation.InviterIdentityId,
            payload));
    }

    /// <summary>
    /// Persists the outbound intent — a <see cref="PeerContact"/> outbound request (when new)
    /// and a PendingAcceptance <see cref="DirectChannel"/> — then dispatches the channel's
    /// domain events so the conversation row materializes without a volatile staging row.
    /// Safe to call before the peer is reachable (PendingOffline): only invitation-pinned
    /// data is persisted, never fetched bundle material.
    /// </summary>
    private async Task<DomainResult<DirectChannel>> PersistOutboundIntentAsync(
        PublicIdentityId ownerId,
        PeerInvitation invitation,
        PeerContact? existingContact,
        CancellationToken ct)
    {
        if (existingContact == null)
        {
            var createContactResult = PeerContact.CreateOutboundRequest(
                ownerId,
                invitation.InviterIdentityId,
                invitation.InviterIdentityKey,
                _timeProvider);

            if (createContactResult.IsFailure)
            {
                return DomainResult<DirectChannel>.Failure(createContactResult.Error);
            }

            await _contactRepo.SaveAsync(createContactResult.Value, ct).ConfigureAwait(false);
        }

        var channelId = ChannelId.DeterministicForDirect(ownerId, invitation.InviterIdentityId, invitation.RelayIdentityId);
        var channel = await _channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        if (channel != null)
        {
            return DomainResult<DirectChannel>.Success(channel);
        }

        var channelResult = DirectChannel.Create(
            channelId,
            ownerId,
            invitation.InviterIdentityId,
            _timeProvider,
            DirectChannelStatus.PendingAcceptance,
            invitation.RelayEndpoint,
            invitation.RelayIdentityId);

        if (channelResult.IsFailure)
        {
            return DomainResult<DirectChannel>.Failure(channelResult.Error);
        }

        channel = channelResult.Value!;

        // New channels default to the 4-week maximum disappearing timer. Local-only
        // mutation — no ExpirationTimerUpdateDto is sent until the channel activates.
        var timerResult = channel.SetDisappearingMessageTimer(DisappearingMessageTimerRules.MaxTimerSeconds);
        if (timerResult.IsFailure)
        {
            return DomainResult<DirectChannel>.Failure(timerResult.Error);
        }

        await _channelRepo.SaveDirectAsync(channel, ct).ConfigureAwait(false);

        try
        {
            foreach (var domainEvt in channel.DomainEvents)
            {
                var appEvt = domainEvt.ToApplicationEvent();
                if (appEvt != null)
                {
                    await _eventPublisher.PublishAsync(appEvt, ct).ConfigureAwait(false);
                }
                else
                {
                    _logger.LogWarning("Unmapped domain event {EventType} skipped during channel event dispatch", domainEvt.GetType().Name);
                }
            }
        }
        finally
        {
            channel.ClearDomainEvents();
        }

        return DomainResult<DirectChannel>.Success(channel);
    }

    private static bool IsTransientNetworkError(DomainError error)
    {
        return error.Code switch
        {
            "PREKEY_BUNDLE_RPC_ERROR" => true,
            "PREKEY_BUNDLE_FETCH_FAILED" => true,
            "PREKEY_BUNDLE_NOT_FOUND" => true,
            "CONNECTION_REFUSED" => true,
            "ENDPOINT_UNREACHABLE" => true,
            "TIMEOUT" => true,
            _ => false
        };
    }
}
