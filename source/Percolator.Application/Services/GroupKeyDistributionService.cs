using System.Buffers.Binary;
using System.Security.Cryptography;
using Percolator.Application.Ports;
using Percolator.Application.Routing;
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
    private const byte MessageTypeSenderKeyDistribution = 0x01;
    public const int DistributionPayloadLength = 1 + 16 + 4 + 4 + 32 + 32; // 89 bytes

    private readonly IGroupSenderKeyRepository _senderKeyRepo;
    private readonly IGroupReceiverSessionRepository _receiverSessionRepo;
    private readonly ISenderKeyDistributionRepository _distributionRepo;
    private readonly IRatchetSessionRepository _ratchetSessionRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly IPairwisePayloadSender _payloadSender;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IPreKeyBundleProvider _preKeyBundleProvider;
    private readonly IHandshakeService _handshakeService;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IPeerContactRepository _peerContactRepo;

    public GroupKeyDistributionService(
        IGroupSenderKeyRepository senderKeyRepo,
        IGroupReceiverSessionRepository receiverSessionRepo,
        ISenderKeyDistributionRepository distributionRepo,
        IRatchetSessionRepository ratchetSessionRepo,
        IChannelRepository channelRepo,
        IPairwisePayloadSender payloadSender,
        ICryptoEngine cryptoEngine,
        IPreKeyBundleProvider preKeyBundleProvider,
        IHandshakeService handshakeService,
        IDateTimeProvider timeProvider,
        ILocalDeviceContext localDeviceContext,
        IPeerContactRepository peerContactRepo)
    {
        _senderKeyRepo = senderKeyRepo ?? throw new ArgumentNullException(nameof(senderKeyRepo));
        _receiverSessionRepo = receiverSessionRepo ?? throw new ArgumentNullException(nameof(receiverSessionRepo));
        _distributionRepo = distributionRepo ?? throw new ArgumentNullException(nameof(distributionRepo));
        _ratchetSessionRepo = ratchetSessionRepo ?? throw new ArgumentNullException(nameof(ratchetSessionRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _preKeyBundleProvider = preKeyBundleProvider ?? throw new ArgumentNullException(nameof(preKeyBundleProvider));
        _handshakeService = handshakeService ?? throw new ArgumentNullException(nameof(handshakeService));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _peerContactRepo = peerContactRepo ?? throw new ArgumentNullException(nameof(peerContactRepo));
    }

    public async ValueTask<DomainResult> EnsureSenderKeyDistributedAsync(
        GroupChannel group,
        PublicIdentityId senderId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(group);

        var localDeviceId = _localDeviceContext.LocalDeviceId;
        var ratchet = await _senderKeyRepo.GetSenderKeyRatchetAsync(group.Id, senderId, localDeviceId, ct);
        if (ratchet == null)
        {
            var initialChainBytes = new byte[32];
            RandomNumberGenerator.Fill(initialChainBytes);
            using var initialChain = ChainKey.FromSpan(initialChainBytes);
            var (signingPriv, signingPub) = _cryptoEngine.GenerateEphemeralKeyPair();
            var signingKey = IdentityKey.FromSpan(signingPub.Span);

            // GetInt32 lower bound is inclusive, upper exclusive — result is always a valid
            // non-zero chain id; no retry loop needed.
            var keyId = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);

            ratchet = new GroupSenderKeyRatchet(
                group.Id,
                senderId,
                localDeviceId,
                initialChain,
                initialIteration: 0,
                keyId: keyId,
                signingPrivateKey: signingPriv,
                authorSigningPublicKey: signingKey);

            await _senderKeyRepo.SaveSenderKeyRatchetAsync(ratchet, ct);
        }

        if (ratchet.AuthorSigningPublicKey == null)
        {
            return DomainResult.Failure(new DomainError(
                "SENDER_KEY_CORRUPT", "Sender key ratchet has no valid chain key or author signing key."));
        }

        var chainId = new SenderKeyChainId(ratchet.KeyId);
        var distributed = await _distributionRepo.GetDistributedRecipientsAsync(group.Id, chainId, ct);
        var distributedPairs = new HashSet<(PublicIdentityId, DeviceId)>(
            distributed.Select(d => (d.RecipientIdentityId, d.RecipientDeviceId)));

        // Fan out per recipient device: every device registered on the peer's contact record,
        // falling back to the primary device when no contact exists yet (on-demand co-members).
        var missingTargets = new List<(PublicIdentityId Recipient, DeviceId Device)>();
        foreach (var member in group.ActiveMembers)
        {
            if (member.Id == senderId)
            {
                continue;
            }

            var devices = await PairwiseSessionEstablishment.ResolveRecipientDevicesAsync(
                _peerContactRepo, senderId, member.Id, ct);
            foreach (var device in devices)
            {
                if (!distributedPairs.Contains((member.Id, device)))
                {
                    missingTargets.Add((member.Id, device));
                }
            }
        }

        if (missingTargets.Count == 0)
        {
            return DomainResult.Success();
        }

        byte[] payload = new byte[DistributionPayloadLength];
        payload[0] = MessageTypeSenderKeyDistribution;
        group.Id.TryWriteBytes(payload.AsSpan(1, 16));
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(17, 4), ratchet.KeyId);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(21, 4), ratchet.Iteration);

        if (!ratchet.TryExportChainKey(payload.AsSpan(25, 32)))
        {
            return DomainResult.Failure(new DomainError(
                "SENDER_KEY_CORRUPT", "Sender key ratchet has no valid chain key or author signing key."));
        }

        ratchet.AuthorSigningPublicKey.Span.CopyTo(payload.AsSpan(57, 32));

        foreach (var (recipient, recipientDevice) in missingTargets)
        {
            // On-demand pairwise session establishment (session-flow §8.1):
            // no contact-approval ceremony is required for group co-members.
            var sessionEnsure = await PairwiseSessionEstablishment.EnsureSessionAsync(
                senderId, localDeviceId, recipient, recipientDevice, group.RelayEndpoint!, _ratchetSessionRepo, _preKeyBundleProvider, _handshakeService, ct);
            if (sessionEnsure.IsFailure)
            {
                return sessionEnsure;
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
        await _senderKeyRepo.DeleteSenderKeyRatchetAsync(channelId, senderId, _localDeviceContext.LocalDeviceId, ct);
        await _distributionRepo.ClearForChannelAsync(channelId, ct);
        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> ProcessInboundDistributionAsync(
        InboundPayloadContext context,
        CancellationToken ct = default)
    {
        if (context.Payload.Length < DistributionPayloadLength)
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_PAYLOAD_SIZE", $"Sender key distribution message must be at least {DistributionPayloadLength} bytes."));
        }

        var span = context.Payload.Span;
        if (span[0] != MessageTypeSenderKeyDistribution)
        {
            return DomainResult.Failure(new DomainError(
                "UNSUPPORTED_SYSTEM_MESSAGE", $"System message type 0x{span[0]:X2} is not recognized."));
        }

        var channelId = ChannelId.FromBytes(span.Slice(1, 16));
        uint keyId = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(17, 4));
        uint iteration = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(21, 4));
        var chainKeyBytes = span.Slice(25, 32).ToArray();
        var signingKeyBytes = span.Slice(57, 32).ToArray();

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

        using var chainKey = ChainKey.FromSpan(chainKeyBytes);
        var signingKey = IdentityKey.FromSpan(signingKeyBytes);

        var receiverSession = new GroupReceiverSession(
            channelId,
            context.SenderIdentityId,
            context.SenderDeviceId,
            chainKey,
            initialIteration: iteration,
            keyId: keyId,
            authorSigningKey: signingKey);

        await _receiverSessionRepo.SaveReceiverSessionAsync(receiverSession, ct);
        return DomainResult.Success();
    }
}
