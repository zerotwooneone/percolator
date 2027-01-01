namespace Percolator.Infrastructure.Plugins.FileTransfer;

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Logging;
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
public sealed class GrpcSwarmTrackerClient : IDistributedTrackerPort, IDisposable
{
    private readonly IPeerGrpcChannelFactory _channelFactory;
    private readonly ILogger<GrpcSwarmTrackerClient> _logger;

    // Per-process CSPRNG seed for deriving swarm peer keys; lives only in RAM and is
    // zeroized on dispose so peer keys cannot be reconstructed after vault lock.
    private readonly byte[] _peerKeySeed = RandomNumberGenerator.GetBytes(32);

    public GrpcSwarmTrackerClient(IPeerGrpcChannelFactory channelFactory, ILogger<GrpcSwarmTrackerClient> logger)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_peerKeySeed);
    }

    /// <summary>
    /// Deterministic per-(swarm, peer) slot-ownership secret. The relay stores only
    /// SHA-256(peer_key), so this value proves ownership on re-announce and unregister
    /// without revealing anything linkable to the peer list.
    /// </summary>
    private byte[] DerivePeerKey(SwarmRendezvousId rendezvousId, EphemeralSwarmPeerId ephemeralPeerId)
    {
        Span<byte> preimage = stackalloc byte[64];
        rendezvousId.Span.CopyTo(preimage);
        ephemeralPeerId.Span.CopyTo(preimage[32..]);
        return HMACSHA256.HashData(_peerKeySeed, preimage);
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

        var exchangeUri = relayEndpoint.ToUri();
        var channel = _channelFactory.GetOrCreateChannel(exchangeUri, ChannelPoolKind.Unauthenticated);
        var client = new SwarmTrackerService.SwarmTrackerServiceClient(channel);

        SwarmAnnounceResponseProto response;
        var peerKey = DerivePeerKey(rendezvousId, ephemeralPeerId);
        try
        {
            var request = new SwarmAnnounceRequestProto
            {
                SwarmRendezvousId = ByteString.CopyFrom(rendezvousId.Span),
                EphemeralPeerId = ByteString.CopyFrom(ephemeralPeerId.Span),
                PeerRole = role == SwarmPeerRole.Seeder ? 1u : 2u,
                RelayTransferCredential = ByteString.CopyFrom(Convert.FromBase64String(transferCredential.Token)),
                PeerKey = ByteString.CopyFrom(peerKey)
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
        finally
        {
            CryptographicOperations.ZeroMemory(peerKey);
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
        if (response.HasStunPort && response.StunPort is >= 1 and <= 65535)
        {
            // Relays bound to a wildcard address (0.0.0.0/[::]) advertise a STUN
            // port with no host — the exchange host the client just connected
            // to is the reachable address for that listener.
            var stunHost = response.HasStunHost && !string.IsNullOrWhiteSpace(response.StunHost)
                ? response.StunHost
                : exchangeUri.Host;
            stunEndpoint = new StunEndpointDescriptor(
                EndpointHost.Parse(stunHost),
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

        // peer_key proves slot ownership — no authenticated credential RPC on teardown.
        var peerKey = DerivePeerKey(rendezvousId, ephemeralPeerId);
        var request = new SwarmUnregisterRequestProto
        {
            SwarmRendezvousId = ByteString.CopyFrom(rendezvousId.Span),
            EphemeralPeerId = ByteString.CopyFrom(ephemeralPeerId.Span),
            PeerKey = ByteString.CopyFrom(peerKey)
        };

        try
        {
            var response = await client.UnregisterAsync(request, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
            if (!response.Removed)
            {
                _logger.LogWarning(
                    "Swarm tracker unregister reported no tracked slot for peer in swarm {SwarmRendezvousId} — slot already expired or never announced.",
                    Convert.ToHexString(rendezvousId.Span.ToArray())[..16]);
            }
        }
        catch (RpcException ex)
        {
            return DomainResult.Failure(new DomainError(
                ex.StatusCode.ToString(),
                $"Swarm tracker unregister failed: {ex.Status.Detail ?? ex.Message}"));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(peerKey);
        }

        return DomainResult.Success();
    }
}
