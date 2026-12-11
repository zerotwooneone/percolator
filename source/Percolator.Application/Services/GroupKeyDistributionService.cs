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
        ICryptoEngine cryptoEngine)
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

            var devices = await PairwiseSessionEstablishment.ResolveRecipientDevicesAsync(
                _peerContactRepo, _deviceRegistrationStore, senderId, member.Id, ct);
            var bootstrappedDevices = new HashSet<DeviceId>();
            if (devices.Count == 0)
            {
                var bootstrap = await PairwiseSessionEstablishment.EnsureSessionForUnknownDeviceAsync(
                    senderId,
                    localDeviceId,
                    member.Id,
                    group.RelayEndpoint,
                    _ratchetSessionRepo,
                    _preKeyBundleProvider,
                    _handshakeInitiator,
                    _deviceRegistrationStore,
                    _peerContactRepo,
                    _cryptoEngine,
                    ct).ConfigureAwait(false);
                if (bootstrap.IsFailure)
                {
                    return DomainResult.Failure(bootstrap.Error!);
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
                var sessionEnsure = await PairwiseSessionEstablishment.EnsureSessionAsync(
                    senderId, localDeviceId, recipient, recipientDevice, group.RelayEndpoint, _ratchetSessionRepo, _preKeyBundleProvider, _handshakeInitiator, ct);
                if (sessionEnsure.IsFailure)
                {
                    return sessionEnsure;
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
                return sendResult;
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
                "UNAUTHORIZED_GROUP", "Sender-key redistribution requires sender and requester to be active group members."));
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
        var sessionEnsure = await PairwiseSessionEstablishment.EnsureSessionAsync(
            senderId,
            localDeviceId,
            requestingPeerId,
            requestingDeviceId,
            group.RelayEndpoint,
            _ratchetSessionRepo,
            _preKeyBundleProvider,
            _handshakeInitiator,
            ct).ConfigureAwait(false);
        if (sessionEnsure.IsFailure)
        {
            return sessionEnsure;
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
                "UNAUTHORIZED_GROUP", "Unauthorized or unaccepted group: no local group channel exists."));
        }

        var activeIds = group.ActiveMembers.Select(m => m.Id).ToHashSet();
        if (!activeIds.Contains(context.RecipientIdentityId) || !activeIds.Contains(context.SenderIdentityId))
        {
            return DomainResult.Failure(new DomainError(
                "UNAUTHORIZED_GROUP", "Unauthorized or unaccepted group: sender or recipient is not an active member."));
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

        return await _signalGroupCipher.ProcessDistributionMessageAsync(
            channelId,
            context.SenderIdentityId,
            context.SenderDeviceId,
            distributionMessage,
            ct).ConfigureAwait(false);
    }
}
