using System.Security.Cryptography;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Security;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Application.Egress;

/// <summary>
/// Relayed 1:1 egress path: padding, direct-ratchet encryption, route resolution, and atomic
/// outbox persistence for pairwise payloads. Extracted from <see cref="OutboundEgressPipeline"/>
/// so pairwise-only consumers never touch the group egress path.
/// </summary>
public sealed class PairwisePayloadSender : IPairwisePayloadSender
{
    private readonly IRatchetSessionRepository _sessionRepo;
    private readonly ISessionWirePacker _sessionWirePacker;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IOutboxRepository _outboxRepo;
    private readonly IPeerMailboxRoutingRepository _routingRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IChannelLockService _channelLockService;
    private readonly IEventPublisher _eventPublisher;

    public PairwisePayloadSender(
        IRatchetSessionRepository sessionRepo,
        ISessionWirePacker sessionWirePacker,
        ICryptoEngine cryptoEngine,
        IOutboxRepository outboxRepo,
        IPeerMailboxRoutingRepository routingRepo,
        IChannelRepository channelRepo,
        IDateTimeProvider timeProvider,
        IChannelLockService channelLockService,
        IEventPublisher eventPublisher)
    {
        _sessionRepo = sessionRepo ?? throw new ArgumentNullException(nameof(sessionRepo));
        _sessionWirePacker = sessionWirePacker ?? throw new ArgumentNullException(nameof(sessionWirePacker));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _outboxRepo = outboxRepo ?? throw new ArgumentNullException(nameof(outboxRepo));
        _routingRepo = routingRepo ?? throw new ArgumentNullException(nameof(routingRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
    }

    public async ValueTask<DomainResult> SendPairwisePayloadAsync(OutboundPayloadContext context, CancellationToken ct = default)
    {
        if (!context.RecipientIdentityId.HasValue)
        {
            return DomainResult.Failure(new DomainError(
                "RECIPIENT_REQUIRED", "Pairwise payload sender requires a recipient identity."));
        }

        // Phase 1: Payload Pack with Bucketed Padding (SYS-PAYLOAD-LENGTH-PADDING)
        byte[] innerPlaintext = new byte[1 + context.Payload.Length];
        innerPlaintext[0] = context.AppId.Value;
        context.Payload.Span.CopyTo(innerPlaintext.AsSpan(1));

        byte[] padded = PayloadPadding.ApplyPadding(innerPlaintext);

        ReadOnlyMemory<byte> packedWireBytes;
        try
        {
            // Phase 2: Crypto Ratchet Step & AD Construction (Scoped Lock)
            var pairwiseLockId = ChannelId.DeterministicForDirect(
                context.SenderIdentityId,
                context.RecipientIdentityId.Value);
            using (await _channelLockService.AcquireLockAsync(pairwiseLockId, ct).ConfigureAwait(false))
            {
                var targetId = context.RecipientIdentityId.Value;
                var session = await _sessionRepo.GetSessionAsync(
                    context.SenderIdentityId, targetId, context.RecipientDeviceId, ct).ConfigureAwait(false);
                if (session == null)
                {
                    return DomainResult.Failure(new DomainError(
                        "SESSION_NOT_FOUND", "No active ratchet session exists for recipient."));
                }

                var stepResult = session.StepSendingChain(_cryptoEngine);
                if (!stepResult.IsSuccess)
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
                        padded,
                        header.EphemeralPublicKey.Span);
                }

                await _sessionRepo.SaveSessionAsync(session, ct).ConfigureAwait(false);

                packedWireBytes = _sessionWirePacker.PackDirectRatchetMessage(header, ciphertext);
            }
        }
        finally
        {
            // Deterministic Zeroization (SYS-DETERMINISTIC-ZEROIZATION)
            CryptographicOperations.ZeroMemory(innerPlaintext);
            CryptographicOperations.ZeroMemory(padded);
        }

        // Phase 3: Route Resolve — direct channel endpoint first, group endpoint fallback
        // (group-scoped pairwise control traffic rides the group relay).
        var directChannel = await _channelRepo.GetDirectByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
        RelayEndpoint? relayEndpoint = directChannel?.RelayEndpoint;
        if (relayEndpoint == null)
        {
            var groupChannel = await _channelRepo.GetGroupByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
            relayEndpoint = groupChannel?.RelayEndpoint;
        }

        if (relayEndpoint == null)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_ENDPOINT", "Channel has no associated RelayEndpoint."));
        }

        var cap = await _routingRepo.GetRouteForExchangeAsync(
            context.RecipientIdentityId.Value,
            relayEndpoint,
            _timeProvider.UtcNow,
            ct).ConfigureAwait(false);

        if (cap == null)
        {
            return DomainResult.Failure(new DomainError(
                "NO_RELAY_ROUTE_AVAILABLE", $"No active relay route available for peer {context.RecipientIdentityId.Value} on {relayEndpoint.Value}."));
        }

        var route = new Delivery.DeliveryRoute(
            DeliveryRouteType.RelayedOneToOne,
            cap.RoutingToken,
            cap.RelayEndpoint,
            cap.DeliveryToken);

        // Phase 4: Atomic Outbox Persistence Guarantee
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
