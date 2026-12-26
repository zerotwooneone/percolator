using System.Security.Cryptography;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Security;
using Percolator.Application.Services;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Application.Egress;

/// <summary>
/// Relayed 1:1 egress path: bucketed padding, route resolution (UAK or Group V2 co-member
/// fallback), and staging one account-level <see cref="OutboxPayloadKind.PairwisePlaintext"/>
/// outbox job (<c>RecipientDeviceId = null</c>). Per-device Double Ratchet / 0-RTT <c>PreKey</c>
/// encryption runs at drain time inside <see cref="OutboxWorker"/> via
/// <see cref="IPairwiseDeviceEncryptor"/>.
/// </summary>
public sealed class PairwisePayloadSender : IPairwisePayloadSender
{
    private readonly IOutboxRepository _outboxRepo;
    private readonly IPeerMailboxRoutingRepository _routingRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly GroupSendEndorsementCoordinator _endorsementCoordinator;

    public PairwisePayloadSender(
        IOutboxRepository outboxRepo,
        IPeerMailboxRoutingRepository routingRepo,
        IChannelRepository channelRepo,
        IDateTimeProvider timeProvider,
        IEventPublisher eventPublisher,
        ILocalDeviceContext localDeviceContext,
        GroupSendEndorsementCoordinator endorsementCoordinator)
    {
        _outboxRepo = outboxRepo ?? throw new ArgumentNullException(nameof(outboxRepo));
        _routingRepo = routingRepo ?? throw new ArgumentNullException(nameof(routingRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _endorsementCoordinator = endorsementCoordinator ?? throw new ArgumentNullException(nameof(endorsementCoordinator));
    }

    public async ValueTask<DomainResult> SendPairwisePayloadAsync(OutboundPayloadContext context, CancellationToken ct = default)
    {
        if (!context.RecipientIdentityId.HasValue)
        {
            return DomainResult.Failure(new DomainError(
                "RECIPIENT_REQUIRED", "Pairwise payload sender requires a recipient identity."));
        }

        var targetId = context.RecipientIdentityId.Value;
        var senderDeviceId = _localDeviceContext.LocalDeviceId;

        // Phase 1: Route Resolve — direct channel endpoint first, group endpoint fallback
        // (group-scoped pairwise control traffic rides the group relay).
        var directChannel = await _channelRepo.GetDirectByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
        var groupChannel = directChannel?.RelayEndpoint == null
            ? await _channelRepo.GetGroupByIdAsync(context.ChannelId, ct).ConfigureAwait(false)
            : null;
        RelayEndpoint? relayEndpoint = directChannel?.RelayEndpoint ?? groupChannel?.RelayEndpoint;
        var relayIdentityId = directChannel?.RelayIdentityId ?? groupChannel?.RelayIdentityId;

        if (relayEndpoint == null)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_ENDPOINT", "Channel has no associated RelayEndpoint."));
        }

        if (!relayIdentityId.HasValue)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_IDENTITY", "Channel has no associated RelayIdentityId."));
        }

        var cap = await _routingRepo.GetRouteForExchangeAsync(
            context.SenderIdentityId,
            targetId,
            relayIdentityId.Value,
            _timeProvider.UtcNow,
            ct).ConfigureAwait(false);

        Delivery.DeliveryRoute route;
        if (cap != null)
        {
            route = new Delivery.DeliveryRoute(
                DeliveryRouteType.RelayedOneToOne,
                targetId,
                cap.RelayEndpoint,
                relayIdentityId.Value,
                cap.DeliveryToken);
        }
        else
        {
            groupChannel ??= await _channelRepo.GetGroupByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
            if (groupChannel == null ||
                !groupChannel.ActiveMembers.Any(m => m.Id == context.SenderIdentityId) ||
                (!groupChannel.ActiveMembers.Any(m => m.Id == targetId) &&
                 !_endorsementCoordinator.HasValidSingleMemberEndorsement(context.ChannelId, context.SenderIdentityId, targetId)))
            {
                return DomainResult.Failure(new DomainError(
                    "NO_RELAY_ROUTE_AVAILABLE", $"No active relay route available for peer {targetId} on {relayEndpoint.Value}."));
            }

            route = Delivery.DeliveryRoute.RelayedOneToOne(targetId, relayEndpoint, relayIdentityId.Value, targetDeliveryToken: null);
        }

        // Phase 2: Payload Pack with Bucketed Padding (SYS-PAYLOAD-LENGTH-PADDING).
        // Per-device Double Ratchet encryption runs at drain time inside OutboxWorker's mismatch
        // retry loop (mirroring Signal's SignalServiceMessageSender) so newly discovered Missing
        // or Stale devices receive this exact triggering message via 0-RTT PreKey without
        // double-stepping unchanged devices.
        byte[] innerPlaintext = new byte[1 + context.Payload.Length];
        innerPlaintext[0] = context.AppId.Value;
        context.Payload.Span.CopyTo(innerPlaintext.AsSpan(1));

        byte[] padded;
        try
        {
            padded = PayloadPadding.ApplyPadding(innerPlaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(innerPlaintext);
        }

        // Phase 3: Atomic Outbox Persistence Guarantee — one account-level PairwisePlaintext job.
        var jobResult = OutboxJob.Create(
            context.ChannelId,
            context.SenderIdentityId,
            senderDeviceId,
            targetId,
            recipientDeviceId: null,
            route,
            padded,
            _timeProvider,
            payloadKind: OutboxPayloadKind.PairwisePlaintext);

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
