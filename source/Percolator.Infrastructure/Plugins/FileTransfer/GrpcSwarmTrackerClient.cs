namespace Percolator.Infrastructure.Plugins.FileTransfer;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Percolator.Apps.FileTransfer.Domain.SwarmCoordination;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;

/// <summary>
/// Pure binary gRPC client for the blinded Exchange SwarmTrackerService over
/// ChannelPoolKind.Unauthenticated. Resolves default Exchange URI via
/// <see cref="IRelayRegistrationRepository"/> when not explicitly supplied.
/// Thread-safe Singleton; zero local JSON, zero Persona IDs.
/// </summary>
public sealed class GrpcSwarmTrackerClient : IDistributedTrackerPort
{
    private readonly IPeerGrpcChannelFactory _channelFactory;
    private readonly IRelayRegistrationRepository _registrationRepository;
    private readonly IRelayTransferCredentialClient _transferCredentialClient;

    public GrpcSwarmTrackerClient(
        IPeerGrpcChannelFactory channelFactory,
        IRelayRegistrationRepository registrationRepository,
        IRelayTransferCredentialClient transferCredentialClient)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
        _registrationRepository = registrationRepository ?? throw new ArgumentNullException(nameof(registrationRepository));
        _transferCredentialClient = transferCredentialClient ?? throw new ArgumentNullException(nameof(transferCredentialClient));
    }

    public async ValueTask<SwarmAnnounceResult> AnnounceAsync(
        SwarmRendezvousId rendezvousId,
        EphemeralSwarmPeerId ephemeralPeerId,
        SwarmPeerRole role,
        RelayEndpoint? relayEndpoint = null,
        RelayTransferCredential? credential = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rendezvousId);
        ArgumentNullException.ThrowIfNull(ephemeralPeerId);

        Uri? exchangeUri = await ResolveExchangeUriAsync(relayEndpoint, ct).ConfigureAwait(false);
        if (exchangeUri == null)
        {
            return new SwarmAnnounceResult([], null, false);
        }

        credential = await ResolveTransferCredentialAsync(exchangeUri, relayEndpoint, credential, ct).ConfigureAwait(false);

        if (credential == null)
        {
            throw new InvalidOperationException(
                "Cannot announce to the swarm tracker without a relay transfer credential.");
        }

        var channel = _channelFactory.GetOrCreateChannel(exchangeUri, ChannelPoolKind.Unauthenticated);
        var client = new SwarmTrackerService.SwarmTrackerServiceClient(channel);

        var request = new SwarmAnnounceRequestProto
        {
            SwarmRendezvousId = ByteString.CopyFrom(rendezvousId.Span),
            EphemeralPeerId = ByteString.CopyFrom(ephemeralPeerId.Span),
            PeerRole = role == SwarmPeerRole.Seeder ? 1u : 2u,
            RelayTransferCredential = ByteString.CopyFrom(Convert.FromBase64String(credential.Token))
        };

        var response = await client.AnnounceAsync(request, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);

        var activePeers = new List<EphemeralSwarmPeerId>(response.ActiveEphemeralPeerIds.Count);
        foreach (var peerBytes in response.ActiveEphemeralPeerIds)
        {
            if (peerBytes.Length == 32)
            {
                activePeers.Add(EphemeralSwarmPeerId.FromSpan(peerBytes.Span));
            }
        }

        StunEndpointDescriptor? stunEndpoint = null;
        if (response.HasStunHost && response.HasStunPort &&
            !string.IsNullOrWhiteSpace(response.StunHost) && response.StunPort is >= 1 and <= 65535)
        {
            stunEndpoint = new StunEndpointDescriptor(
                EndpointHost.Parse(response.StunHost),
                PortNumber.FromInt((int)response.StunPort));
        }

        RelayEndpoint resolvedEndpoint = relayEndpoint ?? RelayEndpoint.FromHostAndPort(exchangeUri.Host, exchangeUri.Port);
        return new SwarmAnnounceResult(activePeers, stunEndpoint, response.SupportsTransferPipe, resolvedEndpoint);
    }

    public async ValueTask UnregisterAsync(
        SwarmRendezvousId rendezvousId,
        EphemeralSwarmPeerId ephemeralPeerId,
        RelayEndpoint? relayEndpoint = null,
        RelayTransferCredential? transferCredential = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rendezvousId);
        ArgumentNullException.ThrowIfNull(ephemeralPeerId);

        Uri? exchangeUri = await ResolveExchangeUriAsync(relayEndpoint, ct).ConfigureAwait(false);
        if (exchangeUri == null)
        {
            return;
        }

        transferCredential = await ResolveTransferCredentialAsync(exchangeUri, relayEndpoint, transferCredential, ct).ConfigureAwait(false);
        if (transferCredential == null)
        {
            // Best-effort unregister: without a tenant credential the relay will
            // reject the call, and the swarm entry TTLs out on its own.
            return;
        }

        var channel = _channelFactory.GetOrCreateChannel(exchangeUri, ChannelPoolKind.Unauthenticated);
        var client = new SwarmTrackerService.SwarmTrackerServiceClient(channel);

        var request = new SwarmUnregisterRequestProto
        {
            SwarmRendezvousId = ByteString.CopyFrom(rendezvousId.Span),
            EphemeralPeerId = ByteString.CopyFrom(ephemeralPeerId.Span),
            RelayTransferCredential = ByteString.CopyFrom(Convert.FromBase64String(transferCredential.Token))
        };

        await client.UnregisterAsync(request, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
    }

    private async ValueTask<RelayTransferCredential?> ResolveTransferCredentialAsync(
        Uri exchangeUri,
        RelayEndpoint? relayEndpoint,
        RelayTransferCredential? credential,
        CancellationToken ct)
    {
        if (credential != null)
        {
            return credential;
        }

        var registrations = await _registrationRepository.GetAllAsync(ct).ConfigureAwait(false);
        var binding = registrations.SelectMany(r => r.Bindings).FirstOrDefault();
        if (binding == null)
        {
            return null;
        }

        var credEndpoint = relayEndpoint ?? RelayEndpoint.FromUri(exchangeUri);
        var credResult = await _transferCredentialClient.GetTransferCredentialAsync(
            credEndpoint,
            binding.OwnerIdentityId,
            ct).ConfigureAwait(false);
        return credResult.IsSuccess ? credResult.Value : null;
    }

    private async ValueTask<Uri?> ResolveExchangeUriAsync(RelayEndpoint? explicitEndpoint, CancellationToken ct)
    {
        if (explicitEndpoint != null)
        {
            return explicitEndpoint.ToUri();
        }

        var registrations = await _registrationRepository.GetAllAsync(ct).ConfigureAwait(false);
        var registration = registrations.FirstOrDefault();
        return registration?.Endpoint.ToUri();
    }
}
