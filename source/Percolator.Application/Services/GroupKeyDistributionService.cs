using Microsoft.Extensions.Logging;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Sessions;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Services;

public sealed class GroupKeyDistributionService : IGroupKeyDistributionService
{
    private readonly ISignalGroupCipher _signalGroupCipher;
    private readonly ISenderKeyDistributionRepository _distributionRepo;
    private readonly IRatchetSessionRepository _ratchetSessionRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly IPairwisePayloadSender _payloadSender;
    private readonly IPreKeyBundleProvider _preKeyBundleProvider;
    private readonly IHandshakeInitiator _handshakeInitiator;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IPeerContactRepository _peerContactRepo;
    private readonly IPeerDeviceRegistrationStore _deviceRegistrationStore;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IRelayAnonymousPreKeyClient _anonymousPreKeyClient;
    private readonly GroupSendEndorsementCoordinator _endorsementCoordinator;
    private readonly IPeerIdentityKeyPinStore _identityKeyPinStore;
    private readonly IEventPublisher _eventPublisher;
    private readonly IChannelLockService _channelLockService;
    private readonly ILogger<GroupKeyDistributionService> _logger;

    public GroupKeyDistributionService(
        ISignalGroupCipher signalGroupCipher,
        ISenderKeyDistributionRepository distributionRepo,
        IRatchetSessionRepository ratchetSessionRepo,
        IChannelRepository channelRepo,
        IPairwisePayloadSender payloadSender,
        IPreKeyBundleProvider preKeyBundleProvider,
        IHandshakeInitiator handshakeInitiator,
        IDateTimeProvider timeProvider,
        ILocalDeviceContext localDeviceContext,
        IPeerContactRepository peerContactRepo,
        IPeerDeviceRegistrationStore deviceRegistrationStore,
        ICryptoEngine cryptoEngine,
        IRelayAnonymousPreKeyClient anonymousPreKeyClient,
        GroupSendEndorsementCoordinator endorsementCoordinator,
        IPeerIdentityKeyPinStore identityKeyPinStore,
        IEventPublisher eventPublisher,
        IChannelLockService channelLockService,
        ILogger<GroupKeyDistributionService> logger)
    {
        _signalGroupCipher = signalGroupCipher ?? throw new ArgumentNullException(nameof(signalGroupCipher));
        _distributionRepo = distributionRepo ?? throw new ArgumentNullException(nameof(distributionRepo));
        _ratchetSessionRepo = ratchetSessionRepo ?? throw new ArgumentNullException(nameof(ratchetSessionRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
        _preKeyBundleProvider = preKeyBundleProvider ?? throw new ArgumentNullException(nameof(preKeyBundleProvider));
        _handshakeInitiator = handshakeInitiator ?? throw new ArgumentNullException(nameof(handshakeInitiator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _peerContactRepo = peerContactRepo ?? throw new ArgumentNullException(nameof(peerContactRepo));
        _deviceRegistrationStore = deviceRegistrationStore ?? throw new ArgumentNullException(nameof(deviceRegistrationStore));
        ArgumentNullException.ThrowIfNull(cryptoEngine);
        _cryptoEngine = cryptoEngine;
        _anonymousPreKeyClient = anonymousPreKeyClient ?? throw new ArgumentNullException(nameof(anonymousPreKeyClient));
        _endorsementCoordinator = endorsementCoordinator ?? throw new ArgumentNullException(nameof(endorsementCoordinator));
        _identityKeyPinStore = identityKeyPinStore ?? throw new ArgumentNullException(nameof(identityKeyPinStore));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask<DomainResult> EnsureSenderKeyDistributedAsync(
        GroupChannel group,
        PublicIdentityId senderId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(group);

        if (group.RelayEndpoint == null)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_ENDPOINT", "Group channel has no associated RelayEndpoint."));
        }

        var localDeviceId = _localDeviceContext.LocalDeviceId;
        var createResult = await _signalGroupCipher.CreateDistributionMessageAsync(
            group.Id, senderId, localDeviceId, ct).ConfigureAwait(false);
        if (createResult.IsFailure)
        {
            return DomainResult.Failure(createResult.Error);
        }

        var distribution = createResult.Value!;
        var chainId = distribution.ChainId;
        var distributed = await _distributionRepo.GetDistributedRecipientsAsync(group.Id, chainId, ct);
        var distributedPairs = new HashSet<(PublicIdentityId, DeviceId)>(
            distributed.Select(d => (d.RecipientIdentityId, d.RecipientDeviceId)));

        // Fan out per recipient device using relay-reconciled registrations or contact state.
        // When neither is available for an on-demand group co-member, ask the relay for its
        // default active device bundle and use the returned device as the bootstrap target.
        var missingTargets = new List<(PublicIdentityId Recipient, DeviceId Device, bool SessionReady)>();
        foreach (var member in group.ActiveMembers)
        {
            if (member.Id == senderId)
            {
                continue;
            }

            var devices = group.RelayIdentityId.HasValue
                ? await PairwiseSessionEstablishment.ResolveRecipientDevicesAsync(
                    _peerContactRepo, _deviceRegistrationStore, senderId, member.Id, group.RelayIdentityId.Value, ct)
                : await PairwiseSessionEstablishment.ResolveRecipientDevicesAsync(
                    _peerContactRepo, senderId, member.Id, ct);
            var bootstrappedDevices = new HashSet<DeviceId>();
            if (devices.Count == 0)
            {
                var bootstrap = await EnsureGroupCoMemberSessionAsync(
                    group.Id,
                    senderId,
                    localDeviceId,
                    member.Id,
                    remoteDeviceId: null,
                    group.RelayEndpoint,
                    group.RelayIdentityId,
                    ct).ConfigureAwait(false);
                if (bootstrap.IsFailure)
                {
                    // Per-member bootstrap is best-effort: a member whose account was
                    // concurrently deleted or whose bundles are unreachable must not
                    // abort distribution to the remaining members.
                    _logger.LogWarning(
                        "Sender-key bootstrap for group {ChannelId} member {Recipient} failed with {ErrorCode}: {ErrorDescription}",
                        group.Id,
                        member.Id.Value,
                        bootstrap.Error!.Code,
                        bootstrap.Error!.Description);
                    continue;
                }

                devices = [bootstrap.Value!];
                bootstrappedDevices.Add(bootstrap.Value!);
            }

            foreach (var device in devices)
            {
                if (!distributedPairs.Contains((member.Id, device)))
                {
                    missingTargets.Add((member.Id, device, bootstrappedDevices.Contains(device)));
                }
            }
        }

        if (missingTargets.Count == 0)
        {
            return DomainResult.Success();
        }

        var payload = distribution.Message.Span.ToArray();

        foreach (var (recipient, recipientDevice, sessionReady) in missingTargets)
        {
            // On-demand pairwise session establishment (session-flow §8.1):
            // no contact-approval ceremony is required for group co-members.
            if (!sessionReady)
            {
                var sessionEnsure = await EnsureGroupCoMemberSessionAsync(
                    group.Id,
                    senderId,
                    localDeviceId,
                    recipient,
                    recipientDevice,
                    group.RelayEndpoint,
                    group.RelayIdentityId,
                    ct).ConfigureAwait(false);
                if (sessionEnsure.IsFailure)
                {
                    // Per-device bootstrap is best-effort: the resolved device set is a
                    // point-in-time snapshot, so a device unlinked concurrently must not
                    // abort distribution to the member's other devices. When the relay
                    // reports the bundle gone, drop the stale registration so the next
                    // resolution stops attempting the dead device.
                    _logger.LogWarning(
                        "Sender-key bootstrap for group {ChannelId} member {Recipient} device {Device} failed with {ErrorCode}: {ErrorDescription}",
                        group.Id,
                        recipient.Value,
                        recipientDevice.Value,
                        sessionEnsure.Error!.Code,
                        sessionEnsure.Error!.Description);
                    if (sessionEnsure.Error!.Code == "PREKEY_BUNDLE_NOT_FOUND" && group.RelayIdentityId.HasValue)
                    {
                        await _deviceRegistrationStore.RemoveAsync(
                            senderId, recipient, group.RelayIdentityId.Value, recipientDevice, ct).ConfigureAwait(false);
                    }
                    continue;
                }
            }

            var outboundContext = new OutboundPayloadContext(
                group.Id,
                senderId,
                recipient,
                recipientDevice,
                AppId.SystemControl,
                payload,
                DeliveryRoute.RelayedOneToOne);

            var sendResult = await _payloadSender.SendPairwisePayloadAsync(outboundContext, ct);
            if (!sendResult.IsSuccess)
            {
                _logger.LogWarning(
                    "Sender-key distribution for group {ChannelId} to {Recipient} device {Device} failed with {ErrorCode}: {ErrorDescription}",
                    group.Id,
                    recipient.Value,
                    recipientDevice.Value,
                    sendResult.Error!.Code,
                    sendResult.Error!.Description);
                continue;
            }

            await _distributionRepo.MarkDistributedAsync(
                new SenderKeyDistributionRecord(
                    group.Id,
                    recipient,
                    recipientDevice,
                    chainId,
                    _timeProvider.UtcNow),
                ct);
        }

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> InvalidateSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        CancellationToken ct = default)
    {
        using var gate = await _channelLockService.AcquireLockAsync(channelId, ct).ConfigureAwait(false);
        await _signalGroupCipher.InvalidateSenderKeyAsync(
            channelId, senderId, _localDeviceContext.LocalDeviceId, ct).ConfigureAwait(false);
        await _distributionRepo.ClearForChannelAsync(channelId, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> RedistributeSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        PublicIdentityId requestingPeerId,
        DeviceId requestingDeviceId,
        CancellationToken ct = default)
    {
        using var gate = await _channelLockService.AcquireLockAsync(channelId, ct).ConfigureAwait(false);

        var group = await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
        if (group == null)
        {
            return DomainResult.Failure(new DomainError(
                "GROUP_NOT_FOUND", "Cannot redistribute a sender key for an unknown group channel."));
        }

        var activeIds = group.ActiveMembers.Select(m => m.Id).ToHashSet();
        if (!activeIds.Contains(senderId) || !activeIds.Contains(requestingPeerId))
        {
            return DomainResult.Failure(new DomainError(
                DomainErrorCodes.UnauthorizedGroup, "Sender-key redistribution requires sender and requester to be active group members."));
        }

        if (group.RelayEndpoint == null)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_ENDPOINT", "Group channel has no associated RelayEndpoint."));
        }

        var localDeviceId = _localDeviceContext.LocalDeviceId;
        var createResult = await _signalGroupCipher.CreateDistributionMessageAsync(
            channelId, senderId, localDeviceId, ct).ConfigureAwait(false);
        if (createResult.IsFailure)
        {
            return DomainResult.Failure(createResult.Error);
        }

        var distribution = createResult.Value!;
        var sessionEnsure = await EnsureGroupCoMemberSessionAsync(
            channelId,
            senderId,
            localDeviceId,
            requestingPeerId,
            requestingDeviceId,
            group.RelayEndpoint,
            group.RelayIdentityId,
            ct).ConfigureAwait(false);
        if (sessionEnsure.IsFailure)
        {
            return DomainResult.Failure(sessionEnsure.Error!);
        }

        var outboundContext = new OutboundPayloadContext(
            channelId,
            senderId,
            requestingPeerId,
            requestingDeviceId,
            AppId.SystemControl,
            distribution.Message.Span.ToArray(),
            DeliveryRoute.RelayedOneToOne);

        var sendResult = await _payloadSender.SendPairwisePayloadAsync(outboundContext, ct).ConfigureAwait(false);
        if (!sendResult.IsSuccess)
        {
            return sendResult;
        }

        await _distributionRepo.MarkDistributedAsync(
            new SenderKeyDistributionRecord(
                channelId,
                requestingPeerId,
                requestingDeviceId,
                distribution.ChainId,
                _timeProvider.UtcNow),
            ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> ProcessInboundDistributionAsync(
        InboundPayloadContext context,
        CancellationToken ct = default)
    {
        if (context.Payload.Length == 0)
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_PAYLOAD_SIZE", "Sender key distribution message cannot be empty."));
        }

        var channelId = context.ChannelId;

        // Consent gate (session-flow §8.2): both the local recipient and the SKDM author
        // must be active members of the target group. Reject otherwise without persisting
        // any receiver session.
        var group = await _channelRepo.GetGroupByIdAsync(channelId, ct);
        if (group == null)
        {
            return DomainResult.Failure(new DomainError(
                DomainErrorCodes.UnauthorizedGroup, "Unauthorized or unaccepted group: no local group channel exists."));
        }

        var activeIds = group.ActiveMembers.Select(m => m.Id).ToHashSet();
        if (!activeIds.Contains(context.RecipientIdentityId) || !activeIds.Contains(context.SenderIdentityId))
        {
            return DomainResult.Failure(new DomainError(
                DomainErrorCodes.UnauthorizedGroup, "Unauthorized or unaccepted group: sender or recipient is not an active member."));
        }

        SenderKeyDistributionMessageBytes distributionMessage;
        try
        {
            distributionMessage = SenderKeyDistributionMessageBytes.FromSpan(context.Payload.Span);
        }
        catch (ArgumentException ex)
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_SENDER_KEY_DISTRIBUTION", $"Invalid native sender key distribution message: {ex.Message}"));
        }

        var result = await _signalGroupCipher.ProcessDistributionMessageAsync(
            channelId,
            context.SenderIdentityId,
            context.SenderDeviceId,
            distributionMessage,
            ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            // A landed sender key unblocks spooled envelopes that raced ahead of the SKDM
            // (SENDER_KEY_MISSING) — notify the drain scheduler to replay the spool.
            await _eventPublisher.PublishAsync(
                new SenderKeyInstalledApplicationEvent(
                    channelId,
                    context.RecipientIdentityId,
                    context.SenderIdentityId,
                    _timeProvider.UtcNow),
                ct).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<DomainResult<DeviceId>> EnsureGroupCoMemberSessionAsync(
        ChannelId groupChannelId,
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId? remoteDeviceId,
        Domain.Delivery.ValueObjects.RelayEndpoint relayEndpoint,
        PublicIdentityId? relayIdentityId,
        CancellationToken ct)
    {
        if (!relayIdentityId.HasValue)
        {
            return DomainResult<DeviceId>.Failure(new DomainError(
                "MISSING_RELAY_IDENTITY", "Group channel has no associated RelayIdentityId."));
        }
        if (remoteDeviceId.HasValue)
        {
            var hasSession = await _ratchetSessionRepo.HasActiveSessionAsync(ownerId, ownerDeviceId, remotePeerId, remoteDeviceId.Value, relayIdentityId.Value, ct).ConfigureAwait(false);
            if (hasSession)
            {
                return DomainResult<DeviceId>.Success(remoteDeviceId.Value);
            }
        }

        // Prefer anonymous pre-key fetch authorized by single-member GroupSendFullToken
        // so non-contact group co-members never leak their social graph to the relay.
        var gse = await _endorsementCoordinator.BuildSingleMemberTokenAsync(
            groupChannelId, ownerId, remotePeerId, ct).ConfigureAwait(false);
        if (gse.IsSuccess && gse.Value != null)
        {
            var anonFetch = await _anonymousPreKeyClient.FetchPreKeyBundleAnonymousAsync(
                relayEndpoint,
                remotePeerId,
                remoteDeviceId,
                null,
                gse.Value,
                ct).ConfigureAwait(false);
            if (anonFetch.IsSuccess && anonFetch.Value != null)
            {
                var bundle = anonFetch.Value;
                if (!bundle.DeviceId.IsValid || (remoteDeviceId.HasValue && bundle.DeviceId != remoteDeviceId.Value))
                {
                    return DomainResult<DeviceId>.Failure(new DomainError(
                        "PREKEY_DEVICE_MISMATCH", "Relay returned a pre-key bundle for an unexpected device."));
                }

                var contact = await _peerContactRepo.GetByPeerIdAsync(ownerId, remotePeerId, ct).ConfigureAwait(false);
                var pinnedKey = contact?.PrimaryPublicKey
                    ?? await _identityKeyPinStore.GetPinnedKeyAsync(ownerId, remotePeerId, ct).ConfigureAwait(false);
                if (pinnedKey != null && !bundle.IdentityKey.Equals(pinnedKey))
                {
                    return DomainResult<DeviceId>.Failure(new DomainError(
                        "IDENTITY_KEY_MISMATCH", "Remote pre-key bundle identity key does not match pinned identity key."));
                }

                if (!_cryptoEngine.VerifyEd25519Signature(bundle.IdentityKey, bundle.SignedPreKey.Span, bundle.SignedPreKeySignature.Span) ||
                    !_cryptoEngine.VerifyEd25519Signature(bundle.IdentityKey, bundle.PqPreKeyPublic.Span, bundle.PqPreKeySignature.Span))
                {
                    return DomainResult<DeviceId>.Failure(new DomainError(
                        "INVALID_PREKEY_SIGNATURE", "Remote pre-key bundle failed SPK or PQSPK signature verification."));
                }

                var pinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
                    ownerId, remotePeerId, bundle.IdentityKey, _timeProvider.UtcNow, IdentityTrustDirection.Sending, ct).ConfigureAwait(false);
                if (pinOutcome == IdentityPinOutcome.KeyMismatch)
                {
                    return DomainResult<DeviceId>.Failure(new DomainError(
                        "IDENTITY_KEY_MISMATCH", "Remote pre-key bundle identity key does not match pinned identity key."));
                }

                var hasSessionForDevice = await _ratchetSessionRepo.HasActiveSessionAsync(ownerId, ownerDeviceId, remotePeerId, bundle.DeviceId, relayIdentityId.Value, ct).ConfigureAwait(false);
                if (hasSessionForDevice)
                {
                    await _deviceRegistrationStore.UpsertAsync(ownerId, remotePeerId, relayIdentityId.Value, bundle.DeviceId, bundle.RegistrationId, ct).ConfigureAwait(false);
                    return DomainResult<DeviceId>.Success(bundle.DeviceId);
                }

                var hs = await _handshakeInitiator.InitiateHandshakeAsync(
                    ownerId, ownerDeviceId, remotePeerId, relayEndpoint, relayIdentityId.Value, bundle, groupChannelId: groupChannelId, ct: ct).ConfigureAwait(false);
                return hs.IsFailure
                    ? DomainResult<DeviceId>.Failure(hs.Error!)
                    : DomainResult<DeviceId>.Success(bundle.DeviceId);
            }
        }

        // Fallback when endorsements are not yet cached locally.
        if (remoteDeviceId.HasValue)
        {
            var ensured = await PairwiseSessionEstablishment.EnsureSessionAsync(
                ownerId, ownerDeviceId, remotePeerId, remoteDeviceId.Value, relayEndpoint, relayIdentityId.Value, _ratchetSessionRepo, _preKeyBundleProvider, _handshakeInitiator, ct).ConfigureAwait(false);
            return ensured.IsFailure
                ? DomainResult<DeviceId>.Failure(ensured.Error!)
                : DomainResult<DeviceId>.Success(remoteDeviceId.Value);
        }

        return await PairwiseSessionEstablishment.EnsureSessionForUnknownDeviceAsync(
            ownerId, ownerDeviceId, remotePeerId, relayEndpoint, relayIdentityId.Value, _ratchetSessionRepo, _preKeyBundleProvider, _handshakeInitiator, _deviceRegistrationStore, _peerContactRepo, _identityKeyPinStore, _cryptoEngine, _timeProvider, ct).ConfigureAwait(false);
    }
}

