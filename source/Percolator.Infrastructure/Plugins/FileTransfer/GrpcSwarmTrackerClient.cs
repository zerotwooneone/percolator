namespace Percolator.Infrastructure.Plugins.FileTransfer;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Percolator.Apps.FileTransfer.Domain.SwarmCoordination;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;

/// <summary>
/// Pure binary gRPC client for the blinded Exchange SwarmTrackerService over
/// ChannelPoolKind.Unauthenticated. Callers supply the channel-resolved Exchange
/// endpoint and persona-scoped transfer credential. Thread-safe Singleton; zero
/// local JSON, zero Persona IDs.
/// </summary>
public sealed class GrpcSwarmTrackerClient : IDistributedTrackerPort
{
    private readonly IPeerGrpcChannelFactory _channelFactory;

    public GrpcSwarmTrackerClient(IPeerGrpcChannelFactory channelFactory)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
    }

    public async ValueTask<DomainResult<SwarmAnnounceResult>> AnnounceAsync(
        SwarmRendezvousId rendezvousId,
        EphemeralSwarmPeerId ephemeralPeerId,
        SwarmPeerRole role,
        RelayEndpoint relayEndpoint,
        RelayTransferCredential transferCredential,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rendezvousId);
        ArgumentNullException.ThrowIfNull(ephemeralPeerId);
        ArgumentNullException.ThrowIfNull(relayEndpoint);
        ArgumentNullException.ThrowIfNull(transferCredential);

        var channel = _channelFactory.GetOrCreateChannel(relayEndpoint.ToUri(), ChannelPoolKind.Unauthenticated);
        var client = new SwarmTrackerService.SwarmTrackerServiceClient(channel);

        SwarmAnnounceResponseProto response;
        try
        {
            var request = new SwarmAnnounceRequestProto
            {
                SwarmRendezvousId = ByteString.CopyFrom(rendezvousId.Span),
                EphemeralPeerId = ByteString.CopyFrom(ephemeralPeerId.Span),
                PeerRole = role == SwarmPeerRole.Seeder ? 1u : 2u,
                RelayTransferCredential = ByteString.CopyFrom(Convert.FromBase64String(transferCredential.Token))
            };

            response = await client.AnnounceAsync(request, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException ex)
        {
            return DomainResult<SwarmAnnounceResult>.Failure(new DomainError(
                ex.StatusCode.ToString(),
                $"Swarm tracker announce failed: {ex.Status.Detail ?? ex.Message}"));
        }
        catch (FormatException ex)
        {
            return DomainResult<SwarmAnnounceResult>.Failure(new DomainError(
                "INVALID_TRANSFER_CREDENTIAL",
                $"Relay transfer credential is not valid base64: {ex.Message}"));
        }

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

        return DomainResult<SwarmAnnounceResult>.Success(
            new SwarmAnnounceResult(activePeers, stunEndpoint, response.SupportsTransferPipe, relayEndpoint));
    }

    public async ValueTask<DomainResult> UnregisterAsync(
        SwarmRendezvousId rendezvousId,
        EphemeralSwarmPeerId ephemeralPeerId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rendezvousId);
        ArgumentNullException.ThrowIfNull(ephemeralPeerId);
        ArgumentNullException.ThrowIfNull(relayEndpoint);

        var channel = _channelFactory.GetOrCreateChannel(relayEndpoint.ToUri(), ChannelPoolKind.Unauthenticated);
        var client = new SwarmTrackerService.SwarmTrackerServiceClient(channel);

        try
        {
            var request = new SwarmUnregisterRequestProto
            {
                SwarmRendezvousId = ByteString.CopyFrom(rendezvousId.Span),
                EphemeralPeerId = ByteString.CopyFrom(ephemeralPeerId.Span)
            };

            await client.UnregisterAsync(request, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException ex)
        {
            return DomainResult.Failure(new DomainError(
                ex.StatusCode.ToString(),
                $"Swarm tracker unregister failed: {ex.Status.Detail ?? ex.Message}"));
        }

        return DomainResult.Success();
    }
}
