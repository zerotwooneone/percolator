namespace Percolator.Infrastructure.Plugins.FileTransfer;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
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
public sealed class GrpcSwarmTrackerClient : IDistributedTrackerPort, IDisposable
{
    private readonly IPeerGrpcChannelFactory _channelFactory;
    private readonly IRelayRegistrationRepository _registrationRepository;
    private readonly IRelayTransferCredentialClient _transferCredentialClient;

    // Per-process CSPRNG seed for deriving swarm peer keys; lives only in RAM and is
    // zeroized on dispose so peer keys cannot be reconstructed after vault lock.
    private readonly byte[] _peerKeySeed = RandomNumberGenerator.GetBytes(32);

    public GrpcSwarmTrackerClient(
        IPeerGrpcChannelFactory channelFactory,
        IRelayRegistrationRepository registrationRepository,
        IRelayTransferCredentialClient transferCredentialClient)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
        _registrationRepository = registrationRepository ?? throw new ArgumentNullException(nameof(registrationRepository));
        _transferCredentialClient = transferCredentialClient ?? throw new ArgumentNullException(nameof(transferCredentialClient));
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

        var peerKey = DerivePeerKey(rendezvousId, ephemeralPeerId);
        try
        {
            var request = new SwarmAnnounceRequestProto
            {
                SwarmRendezvousId = ByteString.CopyFrom(rendezvousId.Span),
                EphemeralPeerId = ByteString.CopyFrom(ephemeralPeerId.Span),
                PeerRole = role == SwarmPeerRole.Seeder ? 1u : 2u,
                RelayTransferCredential = ByteString.CopyFrom(Convert.FromBase64String(credential.Token)),
                PeerKey = ByteString.CopyFrom(peerKey)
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

            RelayEndpoint resolvedEndpoint = relayEndpoint ?? RelayEndpoint.FromHostAndPort(exchangeUri.Host, exchangeUri.Port);
            return new SwarmAnnounceResult(activePeers, stunEndpoint, response.SupportsTransferPipe, resolvedEndpoint);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(peerKey);
        }
    }

    public async ValueTask UnregisterAsync(
        SwarmRendezvousId rendezvousId,
        EphemeralSwarmPeerId ephemeralPeerId,
        RelayEndpoint? relayEndpoint = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rendezvousId);
        ArgumentNullException.ThrowIfNull(ephemeralPeerId);

        Uri? exchangeUri = await ResolveExchangeUriAsync(relayEndpoint, ct).ConfigureAwait(false);
        if (exchangeUri == null)
        {
            return;
        }

        var channel = _channelFactory.GetOrCreateChannel(exchangeUri, ChannelPoolKind.Unauthenticated);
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
            await client.UnregisterAsync(request, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(peerKey);
        }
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

        // Resolve only against the registration whose endpoint matches the target relay —
        // picking a binding across all personas leaks that persona's OwnerIdentityId to
        // an unrelated relay during the authenticated credential RPC.
        var registrations = await _registrationRepository.GetAllAsync(ct).ConfigureAwait(false);
        var registration = registrations.FirstOrDefault(r => r.Endpoint.ToUri() == exchangeUri);
        var binding = registration?.Bindings.FirstOrDefault();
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
