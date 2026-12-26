namespace Percolator.Application.Connections;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Application.Profiles;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;

/// <summary>
/// Scoped application workflow coordinating acceptance, rejection, and blocking of quarantined inbound contact requests.
/// Enforces domain boundary rules and completes peer handshake ratchets ([SYS-BLOCK-WIRE-INDISTINGUISHABILITY], [DEC-PULL-BASED-CONSENT-STAGING]).
/// </summary>
public sealed class InboundConnectionWorkflow : IInboundConnectionWorkflow
{
    private readonly IContactRequestCoordinator _contactCoordinator;
    private readonly IHandshakeResponder _handshakeResponder;
    private readonly IPendingHandshakeRepository _pendingHandshakeRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly IPeerMailboxRoutingRepository _routingRepo;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IEventPublisher _eventPublisher;
    private readonly IInitialHandshakePayloadProvider _initialPayloadProvider;
    private readonly IPayloadSender _payloadSender;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly ILogger<InboundConnectionWorkflow> _logger;

    public InboundConnectionWorkflow(
        IContactRequestCoordinator contactCoordinator,
        IHandshakeResponder handshakeResponder,
        IPendingHandshakeRepository pendingHandshakeRepo,
        IChannelRepository channelRepo,
        IPeerMailboxRoutingRepository routingRepo,
        IRelayDirectory relayDirectory,
        IDateTimeProvider timeProvider,
        IEventPublisher eventPublisher,
        IInitialHandshakePayloadProvider initialPayloadProvider,
        IPayloadSender payloadSender,
        ILocalDeviceContext localDeviceContext,
        ILogger<InboundConnectionWorkflow> logger)
    {
        _contactCoordinator = contactCoordinator ?? throw new ArgumentNullException(nameof(contactCoordinator));
        _handshakeResponder = handshakeResponder ?? throw new ArgumentNullException(nameof(handshakeResponder));
        _pendingHandshakeRepo = pendingHandshakeRepo ?? throw new ArgumentNullException(nameof(pendingHandshakeRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _routingRepo = routingRepo ?? throw new ArgumentNullException(nameof(routingRepo));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _initialPayloadProvider = initialPayloadProvider ?? throw new ArgumentNullException(nameof(initialPayloadProvider));
        _payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DomainResult<bool>> AcceptRequestAsync(
        PublicIdentityId personaId,
        PublicIdentityId requesterId,
        CancellationToken ct = default)
    {
        if (!personaId.IsValid || !requesterId.IsValid)
        {
            return DomainResult<bool>.Failure(new DomainError("INVALID_IDENTITY", "Invalid persona or requester identity ID."));
        }

        _logger.LogInformation("Accepting inbound contact request from {RequesterId} for persona {PersonaId}", requesterId, personaId);

        var approveResult = await _contactCoordinator.ApproveRequestAsync(
            personaId, requesterId, PeerTrustLevel.Tofu, ct).ConfigureAwait(false);

        if (!approveResult.IsSuccess)
        {
            _logger.LogWarning("Failed to approve contact {RequesterId}: {Error}", requesterId, approveResult.Error.Description);
            return DomainResult<bool>.Failure(approveResult.Error);
        }

        var completeResult = await _handshakeResponder.CompletePendingHandshakeAsync(
            personaId, requesterId, ct).ConfigureAwait(false);

        if (!completeResult.IsSuccess)
        {
            _logger.LogWarning("Failed to complete pending handshake for {RequesterId}: {Error}. Reverting contact approval.", requesterId, completeResult.Error.Description);
            await _contactCoordinator.RejectRequestAsync(personaId, requesterId, block: false, ct).ConfigureAwait(false);
            return DomainResult<bool>.Failure(completeResult.Error);
        }

        var routing = await _routingRepo.GetByPeerIdAsync(personaId, requesterId, ct).ConfigureAwait(false);
        if (routing == null || routing.RelayEndpoint == null)
        {
            _logger.LogWarning("Missing relay routing capability for peer {RequesterId}", requesterId);
            return DomainResult<bool>.Failure(new DomainError(
                "MISSING_RELAY_ENDPOINT", $"No relay routing capability found for peer {requesterId}."));
        }

        var relayEndpoint = routing.RelayEndpoint;
        var relayEntry = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(entry => entry.Endpoint == relayEndpoint);
        if (relayEntry == null)
        {
            _logger.LogWarning("No linked relay matches routing endpoint {Endpoint} for peer {RequesterId}", relayEndpoint, requesterId);
            return DomainResult<bool>.Failure(new DomainError(
                "RELAY_NOT_FOUND", $"No linked relay matches the routing endpoint {relayEndpoint}."));
        }
        var relayIdentityId = relayEntry.RelayIdentityId;
        var channelId = ChannelId.DeterministicForDirect(personaId, requesterId, relayIdentityId);

        var existingChannel = await _channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        DirectChannel channel;
        if (existingChannel == null)
        {
            var channelResult = DirectChannel.Create(
                channelId,
                personaId,
                requesterId,
                _timeProvider,
                DirectChannelStatus.Active,
                relayEndpoint,
                relayIdentityId);

            if (!channelResult.IsSuccess)
            {
                _logger.LogWarning("Failed to create direct channel for {RequesterId}: {Error}", requesterId, channelResult.Error.Description);
                return DomainResult<bool>.Failure(channelResult.Error);
            }

            channel = channelResult.Value!;
        }
        else
        {
            channel = existingChannel;
            var activateResult = channel.Activate(_timeProvider, relayEndpoint, relayIdentityId);
            if (!activateResult.IsSuccess)
            {
                return DomainResult<bool>.Failure(activateResult.Error);
            }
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

        try
        {
            var initialPayload = await _initialPayloadProvider.CreateInitialPayloadAsync(personaId, channel.Id, ct).ConfigureAwait(false);
            if (initialPayload.HasValue)
            {
                var sendRes = await _payloadSender.SendPayloadAsync(
                    new OutboundPayloadContext(
                        channel.Id,
                        personaId,
                        requesterId,
                        _localDeviceContext.LocalDeviceId,
                        initialPayload.Value.AppId,
                        initialPayload.Value.Payload,
                        DeliveryRoute.RelayedOneToOne),
                    ct).ConfigureAwait(false);
                if (sendRes.IsFailure)
                {
                    _logger.LogWarning(
                        "Initial profile capability share-back after accepting {RequesterId} failed: {Code} - {Description}",
                        requesterId, sendRes.Error.Code, sendRes.Error.Description);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Non-fatal error sharing profile capability after accepting {RequesterId}.", requesterId);
        }

        return DomainResult<bool>.Success(true);
    }

    public async Task<DomainResult<bool>> RejectRequestAsync(
        PublicIdentityId personaId,
        PublicIdentityId requesterId,
        CancellationToken ct = default)
    {
        if (!personaId.IsValid || !requesterId.IsValid)
        {
            return DomainResult<bool>.Failure(new DomainError("INVALID_IDENTITY", "Invalid persona or requester identity ID."));
        }

        _logger.LogInformation("Rejecting inbound request from {RequesterId} for persona {PersonaId}", requesterId, personaId);

        try
        {
            await _pendingHandshakeRepo.DeletePendingHandshakesAsync(personaId, requesterId, ct).ConfigureAwait(false);
            var rejectResult = await _contactCoordinator.RejectRequestAsync(personaId, requesterId, block: false, ct).ConfigureAwait(false);
            if (!rejectResult.IsSuccess)
            {
                return DomainResult<bool>.Failure(rejectResult.Error);
            }

            return DomainResult<bool>.Success(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception while rejecting request from {RequesterId}", requesterId);
            return DomainResult<bool>.Failure(new DomainError("REJECT_FAILED", ex.Message));
        }
    }

    public async Task<DomainResult<bool>> BlockRequestAsync(
        PublicIdentityId personaId,
        PublicIdentityId requesterId,
        CancellationToken ct = default)
    {
        if (!personaId.IsValid || !requesterId.IsValid)
        {
            return DomainResult<bool>.Failure(new DomainError("INVALID_IDENTITY", "Invalid persona or requester identity ID."));
        }

        _logger.LogInformation("Blocking requester {RequesterId} per SYS-BLOCK-WIRE-INDISTINGUISHABILITY", requesterId);

        try
        {
            await _pendingHandshakeRepo.DeletePendingHandshakesAsync(personaId, requesterId, ct).ConfigureAwait(false);
            var rejectResult = await _contactCoordinator.RejectRequestAsync(personaId, requesterId, block: true, ct).ConfigureAwait(false);
            if (!rejectResult.IsSuccess)
            {
                return DomainResult<bool>.Failure(rejectResult.Error);
            }

            return DomainResult<bool>.Success(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception while blocking requester {RequesterId}", requesterId);
            return DomainResult<bool>.Failure(new DomainError("BLOCK_FAILED", ex.Message));
        }
    }
}
