namespace Percolator.Application.Services;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Connections;
using Percolator.Application.Invitations;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Host implementation of IPeerConnectionService exposed to plugins via PluginSdk.
/// Orchestrates prekey retrieval, pairwise X3DH handshake initiation, and direct channel provisioning.
/// </summary>
public sealed class PeerConnectionService : IPeerConnectionService
{
    private readonly PublicIdentityId _localIdentityId;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IPreKeyBundleProvider _preKeyBundleProvider;
    private readonly IHandshakeInitiator _handshakeInitiator;
    private readonly IChannelRepository _channelRepository;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IPeerMailboxRoutingRepository _routingRepository;
    private readonly IPeerContactRepository _contactRepository;
    private readonly IEventPublisher _eventPublisher;
    private readonly IInitialHandshakePayloadProvider _initialPayloadProvider;
    private readonly IOutboundConnectionWorkflow _outboundWorkflow;
    private readonly IRelayDirectory _relayDirectory;

    public PeerConnectionService(
        PublicIdentityId localIdentityId,
        ILocalDeviceContext localDeviceContext,
        IPreKeyBundleProvider preKeyBundleProvider,
        IHandshakeInitiator handshakeInitiator,
        IChannelRepository channelRepository,
        IDateTimeProvider timeProvider,
        IPeerMailboxRoutingRepository routingRepository,
        IPeerContactRepository contactRepository,
        IEventPublisher eventPublisher,
        IInitialHandshakePayloadProvider initialPayloadProvider,
        IOutboundConnectionWorkflow outboundWorkflow,
        IRelayDirectory relayDirectory)
    {
        _localIdentityId = localIdentityId;
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _preKeyBundleProvider = preKeyBundleProvider ?? throw new ArgumentNullException(nameof(preKeyBundleProvider));
        _handshakeInitiator = handshakeInitiator ?? throw new ArgumentNullException(nameof(handshakeInitiator));
        _channelRepository = channelRepository ?? throw new ArgumentNullException(nameof(channelRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _routingRepository = routingRepository ?? throw new ArgumentNullException(nameof(routingRepository));
        _contactRepository = contactRepository ?? throw new ArgumentNullException(nameof(contactRepository));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _initialPayloadProvider = initialPayloadProvider ?? throw new ArgumentNullException(nameof(initialPayloadProvider));
        _outboundWorkflow = outboundWorkflow ?? throw new ArgumentNullException(nameof(outboundWorkflow));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
    }

    public async Task<DomainResult<PeerConnectionResult>> ConnectWithInvitationAsync(
        PublicIdentityId ownerId,
        PeerInvitation invitation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(invitation);

        var payload = PeerInvitationPayload.FromDomain(invitation);
        var result = await _outboundWorkflow.ConnectAsync(ownerId, payload, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);

        if (result.IsFailure)
        {
            return DomainResult<PeerConnectionResult>.Failure(result.Error);
        }

        var connection = result.Value!;
        if (connection.Status == OutboundConnectionStatus.PendingOffline)
        {
            return DomainResult<PeerConnectionResult>.Failure(new DomainError(
                "PEER_CONNECTION_PENDING", "Peer is offline; connection is pending and no end-to-end session has been established."));
        }

        if (connection.RemoteDeviceId is not { } remoteDeviceId)
        {
            return DomainResult<PeerConnectionResult>.Failure(new DomainError(
                "MISSING_REMOTE_DEVICE_ID", "Connected outbound workflow did not report the remote device identity."));
        }

        var channelId = ChannelId.DeterministicForDirect(ownerId, invitation.InviterIdentityId, invitation.RelayIdentityId);
        return DomainResult<PeerConnectionResult>.Success(new PeerConnectionResult(channelId, remoteDeviceId));
    }

    public async Task<DomainResult<PeerConnectionResult>> ConnectToPeerAsync(
        PublicIdentityId targetPeerId,
        DeviceId? targetDeviceId = null,
        RelayEndpoint? relayEndpoint = null,
        CancellationToken ct = default)
    {
        if (!targetPeerId.IsValid)
        {
            return DomainResult<PeerConnectionResult>.Failure(new DomainError(
                "INVALID_PEER_ID", "Target peer identity is invalid."));
        }

        if (relayEndpoint == null)
        {
            return DomainResult<PeerConnectionResult>.Failure(new DomainError(
                "MISSING_RELAY_ENDPOINT", "RelayEndpoint is required to connect to peer."));
        }

        var relayEntry = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(entry => entry.Endpoint == relayEndpoint);
        if (relayEntry == null)
        {
            return DomainResult<PeerConnectionResult>.Failure(new DomainError(
                "RELAY_NOT_FOUND", "No linked relay matches the supplied endpoint."));
        }
        var relayIdentityId = relayEntry.RelayIdentityId;

        // 1. Fetch consumable PreKeyBundle using the driven port
        var bundleResult = await _preKeyBundleProvider.FetchConsumableBundleAsync(
            _localIdentityId,
            targetPeerId,
            targetDeviceId,
            relayEndpoint,
            ct).ConfigureAwait(false);

        if (bundleResult.IsFailure)
        {
            return DomainResult<PeerConnectionResult>.Failure(bundleResult.Error);
        }

        if (bundleResult.Value is not { } bundle)
        {
            return DomainResult<PeerConnectionResult>.Failure(new DomainError(
                "NULL_PREKEY_BUNDLE", "Relay returned no pre-key bundle."));
        }

        if (!bundle.DeviceId.IsValid)
        {
            return DomainResult<PeerConnectionResult>.Failure(new DomainError(
                "INVALID_REMOTE_DEVICE_ID", "Relay returned a pre-key bundle without a concrete non-zero device id."));
        }

        if (targetDeviceId.HasValue && bundle.DeviceId != targetDeviceId.Value)
        {
            return DomainResult<PeerConnectionResult>.Failure(new DomainError(
                "PREKEY_DEVICE_MISMATCH", "Relay returned a pre-key bundle for a different device than requested."));
        }

        // 2. Ensure DirectChannel exists
        var channelId = await EnsureDirectChannelAsync(targetPeerId, relayEndpoint, relayIdentityId, ct).ConfigureAwait(false);

        // 3. Ensure PeerContact exists for the connected peer
        await EnsureContactAsync(targetPeerId, bundle.IdentityKey, ct).ConfigureAwait(false);

        // 4. Build initial 0-RTT capability payload via provider
        var initialPayloadResult = await _initialPayloadProvider.CreateInitialPayloadAsync(
            _localIdentityId,
            channelId,
            ct).ConfigureAwait(false);

        var (initialAppId, initialPayload) = initialPayloadResult.HasValue
            ? (initialPayloadResult.Value.AppId, initialPayloadResult.Value.Payload.ToArray())
            : ((AppId?)null, (byte[]?)null);

        // 5. Initiate pairwise X3DH handshake via the handshake initiator
        var handshakeResult = await _handshakeInitiator.InitiateHandshakeAsync(
            _localIdentityId,
            _localDeviceContext.LocalDeviceId,
            targetPeerId,
            relayEndpoint,
            relayIdentityId,
            bundle,
            initialAppId,
            initialPayload,
            ct: ct).ConfigureAwait(false);

        if (!handshakeResult.IsSuccess)
        {
            return DomainResult<PeerConnectionResult>.Failure(handshakeResult.Error);
        }

        return DomainResult<PeerConnectionResult>.Success(new PeerConnectionResult(channelId, bundle.DeviceId));
    }

    private async Task<ChannelId> EnsureDirectChannelAsync(PublicIdentityId targetPeerId, RelayEndpoint relayEndpoint, PublicIdentityId relayIdentityId, CancellationToken ct)
    {
        var channelId = ChannelId.DeterministicForDirect(_localIdentityId, targetPeerId, relayIdentityId);
        var existingChannel = await _channelRepository.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        if (existingChannel != null)
        {
            return existingChannel.Id;
        }

        var newChannelResult = DirectChannel.Create(
            channelId,
            _localIdentityId,
            targetPeerId,
            _timeProvider,
            DirectChannelStatus.PendingAcceptance,
            relayEndpoint,
            relayIdentityId);

        if (newChannelResult.IsSuccess)
        {
            var channel = newChannelResult.Value!;
            await _channelRepository.SaveDirectAsync(channel, ct).ConfigureAwait(false);
            try
            {
                foreach (var domainEvt in channel.DomainEvents)
                {
                    var appEvt = domainEvt.ToApplicationEvent();
                    if (appEvt != null)
                    {
                        await _eventPublisher.PublishAsync(appEvt, ct).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                channel.ClearDomainEvents();
            }
        }

        return channelId;
    }

    private async Task EnsureContactAsync(PublicIdentityId targetPeerId, IdentityKey identityKey, CancellationToken ct)
    {
        var existingContact = await _contactRepository.GetByPeerIdAsync(_localIdentityId, targetPeerId, ct).ConfigureAwait(false);
        if (existingContact == null)
        {
            var contactResult = PeerContact.CreateOutboundRequest(_localIdentityId, targetPeerId, identityKey, _timeProvider);
            if (contactResult.IsSuccess)
            {
                await _contactRepository.SaveAsync(contactResult.Value!, ct).ConfigureAwait(false);
            }
        }
    }
}
