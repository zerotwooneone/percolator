namespace Percolator.Application.Egress;

using System;
using System.Collections.Generic;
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
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;
using PluginRoute = Percolator.PluginSdk.DeliveryRoute;

public sealed class OutboundEgressPipeline : IPayloadSender
{
    private readonly IPairwisePayloadSender _pairwiseSender;
    private readonly IGroupSenderKeyRepository _groupSenderKeyRepo;
    private readonly ISessionWirePacker _sessionWirePacker;
    private readonly ICryptoEngine _cryptoEngine;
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
        IGroupSenderKeyRepository groupSenderKeyRepo,
        ISessionWirePacker sessionWirePacker,
        ICryptoEngine cryptoEngine,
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
        _groupSenderKeyRepo = groupSenderKeyRepo ?? throw new ArgumentNullException(nameof(groupSenderKeyRepo));
        _sessionWirePacker = sessionWirePacker ?? throw new ArgumentNullException(nameof(sessionWirePacker));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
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
        GroupChannel groupChannel;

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
                        "CHANNEL_NOT_FOUND", "Group channel was not found for sender key distribution."));
                }

                var distributionResult = await _groupKeyDistributionService.EnsureSenderKeyDistributedAsync(
                    groupChannel, context.SenderIdentityId, ct).ConfigureAwait(false);
                if (distributionResult.IsFailure)
                {
                    return DomainResult.Failure(distributionResult.Error!);
                }

                var ratchet = await _groupSenderKeyRepo.GetSenderKeyRatchetAsync(
                    context.ChannelId, context.SenderIdentityId, _localDeviceContext.LocalDeviceId, ct).ConfigureAwait(false);

                if (ratchet == null)
                {
                    return DomainResult.Failure(new DomainError(
                        "SENDER_KEY_RATCHET_NOT_FOUND", "No active group sender key ratchet exists for channel."));
                }

                var advanceResult = ratchet.Advance(_cryptoEngine);
                if (!advanceResult.IsSuccess)
                {
                    return DomainResult.Failure(advanceResult.Error!);
                }

                var (iteration, msgKey) = advanceResult.Value;
                byte[] ciphertext;
                using (msgKey)
                using (var expanded = msgKey.Expand(iteration))
                {
                    ciphertext = _cryptoEngine.EncryptAesGcm(
                        expanded.CipherKey,
                        expanded.Nonce,
                        padded,
                        ReadOnlySpan<byte>.Empty);
                }

                var signResult = ratchet.SignPayload(ciphertext, _cryptoEngine);
                if (!signResult.IsSuccess)
                {
                    return DomainResult.Failure(signResult.Error!);
                }

                var signature = signResult.Value!;
                await _groupSenderKeyRepo.SaveSenderKeyRatchetAsync(ratchet, ct).ConfigureAwait(false);

                packedWireBytes = _sessionWirePacker.PackGroupMessage(context.ChannelId, iteration, signature, ciphertext);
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
        if (groupChannel.RelayEndpoint == null)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_ENDPOINT", "Group channel has no associated RelayEndpoint."));
        }

        // Transient fan-out (session-flow §8.3): resolve routing tokens for active members
        // only. Invited/declined/expired members never receive dispatches. Members without a
        // currently routable mailbox on the group relay are skipped for this dispatch.
        var targetTokens = new List<BlindedRoutingToken>();
        foreach (var member in groupChannel.ActiveMembers)
        {
            if (member.Id == context.SenderIdentityId)
            {
                continue;
            }

            var memberRoute = await _routingRepo.GetRouteForExchangeAsync(
                member.Id,
                groupChannel.RelayEndpoint,
                _timeProvider.UtcNow,
                ct).ConfigureAwait(false);

            if (memberRoute != null)
            {
                targetTokens.Add(memberRoute.RoutingToken);
            }
        }

        var route = Delivery.DeliveryRoute.RelayedGroup(context.ChannelId, groupChannel.RelayEndpoint, targetTokens);

        // -------------------------------------------------------------
        // Phase 4: Atomic Outbox Persistence Guarantee
        // -------------------------------------------------------------
        var jobResult = OutboxJob.Create(
            context.ChannelId,
            context.SenderIdentityId,
            context.RecipientIdentityId,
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
