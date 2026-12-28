namespace Percolator.Application.Egress;

using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Security;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Security.Ports;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;

public sealed class OutboundEgressPipeline : IPayloadSender
{
    private readonly IPairwisePayloadSender _pairwiseSender;
    private readonly ISignalGroupCipher _signalGroupCipher;
    private readonly ISessionWirePacker _sessionWirePacker;
    private readonly IOutboxRepository _outboxRepo;
    private readonly IPeerMailboxRoutingRepository _routingRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IChannelLockService _channelLockService;
    private readonly IEventPublisher _eventPublisher;
    private readonly IGroupKeyDistributionService _groupKeyDistributionService;
    private readonly ILocalDeviceContext _localDeviceContext;

    public OutboundEgressPipeline(
        IPairwisePayloadSender pairwiseSender,
        ISignalGroupCipher signalGroupCipher,
        ISessionWirePacker sessionWirePacker,
        IOutboxRepository outboxRepo,
        IPeerMailboxRoutingRepository routingRepo,
        IChannelRepository channelRepo,
        IDateTimeProvider timeProvider,
        IChannelLockService channelLockService,
        IEventPublisher eventPublisher,
        IGroupKeyDistributionService groupKeyDistributionService,
        ILocalDeviceContext localDeviceContext)
    {
        _pairwiseSender = pairwiseSender ?? throw new ArgumentNullException(nameof(pairwiseSender));
        _signalGroupCipher = signalGroupCipher ?? throw new ArgumentNullException(nameof(signalGroupCipher));
        _sessionWirePacker = sessionWirePacker ?? throw new ArgumentNullException(nameof(sessionWirePacker));
        _outboxRepo = outboxRepo ?? throw new ArgumentNullException(nameof(outboxRepo));
        _routingRepo = routingRepo ?? throw new ArgumentNullException(nameof(routingRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _groupKeyDistributionService = groupKeyDistributionService ?? throw new ArgumentNullException(nameof(groupKeyDistributionService));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
    }

    public async ValueTask<DomainResult> SendPayloadAsync(OutboundPayloadContext context, CancellationToken ct = default)
    {
        if (context.RecipientIdentityId.HasValue)
        {
            return await _pairwiseSender.SendPairwisePayloadAsync(context, ct).ConfigureAwait(false);
        }

        return await SendGroupBroadcastAsync(context, ct).ConfigureAwait(false);
    }

    private async Task<DomainResult> SendGroupBroadcastAsync(OutboundPayloadContext context, CancellationToken ct)
    {
        // -------------------------------------------------------------
        // Phase 1: Payload Pack with Bucketed Padding (SYS-PAYLOAD-LENGTH-PADDING)
        // -------------------------------------------------------------
        byte[] innerPlaintext = new byte[1 + context.Payload.Length];
        innerPlaintext[0] = context.AppId.Value;
        context.Payload.Span.CopyTo(innerPlaintext.AsSpan(1));

        byte[] padded = PayloadPadding.ApplyPadding(innerPlaintext);

        ReadOnlyMemory<byte> packedWireBytes;
        GroupChannel? groupChannel;

        try
        {
            // -------------------------------------------------------------
            // Phase 2: Sender-Key Step (Scoped Lock)
            // -------------------------------------------------------------
            using (await _channelLockService.AcquireLockAsync(context.ChannelId, ct).ConfigureAwait(false))
            {
                // Lazy sender-key distribution before encryption (session-flow §8.1).
                // Only active members receive SKDMs; invited/declined/expired members are excluded.
                groupChannel = await _channelRepo.GetGroupByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
                if (groupChannel == null)
                {
                    return DomainResult.Failure(new DomainError(
                        DomainErrorCodes.ChannelNotFound, "Group channel was not found for sender key distribution."));
                }

                var distributionResult = await _groupKeyDistributionService.EnsureSenderKeyDistributedAsync(
                    groupChannel, context.SenderIdentityId, ct).ConfigureAwait(false);
                if (distributionResult.IsFailure)
                {
                    return DomainResult.Failure(distributionResult.Error!);
                }

                var encryptResult = await _signalGroupCipher.EncryptGroupMessageAsync(
                    context.ChannelId,
                    context.SenderIdentityId,
                    _localDeviceContext.LocalDeviceId,
                    padded,
                    ct).ConfigureAwait(false);
                if (encryptResult.IsFailure)
                {
                    return DomainResult.Failure(encryptResult.Error!);
                }

                packedWireBytes = _sessionWirePacker.PackGroupMessage(context.ChannelId, encryptResult.Value!);
            }
        }
        finally
        {
            // Deterministic Zeroization (SYS-DETERMINISTIC-ZEROIZATION)
            CryptographicOperations.ZeroMemory(innerPlaintext);
            CryptographicOperations.ZeroMemory(padded);
        }

        // -------------------------------------------------------------
        // Phase 3: Route Resolve — reuses the group aggregate already loaded for distribution.
        // -------------------------------------------------------------
        if (groupChannel?.RelayEndpoint == null)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_ENDPOINT", "Group channel has no associated RelayEndpoint."));
        }

        if (groupChannel.RelayIdentityId == null)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_IDENTITY", "Group channel has no associated RelayIdentityId."));
        }

        var relayEndpoint = groupChannel.RelayEndpoint;

        // Transient fan-out (session-flow §8.3): routing tokens are NOT resolved here.
        // Token resolution happens at drain time in the TransportDispatcher against the
        // current active membership, so the persisted outbox embeds zero routing tokens and
        // roster changes between enqueue and drain are honored.
        var route = Delivery.DeliveryRoute.RelayedGroup(context.ChannelId, relayEndpoint, groupChannel.RelayIdentityId.Value);

        // -------------------------------------------------------------
        // Phase 4: Atomic Outbox Persistence Guarantee
        // -------------------------------------------------------------
        var jobResult = OutboxJob.Create(
            context.ChannelId,
            context.SenderIdentityId,
            _localDeviceContext.LocalDeviceId,
            context.RecipientIdentityId,
            recipientDeviceId: null,
            route,
            packedWireBytes,
            _timeProvider);

        if (!jobResult.IsSuccess)
        {
            return DomainResult.Failure(jobResult.Error!);
        }

        var job = jobResult.Value!;
        await _outboxRepo.SaveAsync(job, ct).ConfigureAwait(false);

        if (job.Status == OutboxStatus.Pending)
        {
            await _eventPublisher.PublishAsync(
                new OutboxJobEnqueuedEvent(job.Id, job.OwnerIdentityId, _timeProvider.UtcNow), ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }
}
