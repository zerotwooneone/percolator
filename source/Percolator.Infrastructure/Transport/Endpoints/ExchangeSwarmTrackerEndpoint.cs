namespace Percolator.Infrastructure.Transport.Endpoints;

using System;
using System.Net;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport.Relay;

public sealed class ExchangeSwarmTrackerEndpoint : SwarmTrackerService.SwarmTrackerServiceBase
{
    private readonly InMemorySwarmTrackerRegistry _registry;
    private readonly IRelayHostingPolicyProvider _policyProvider;
    private readonly IUdpStunEndpointProvider _stunEndpointProvider;
    private readonly RelayEphemeralTokenStore _ephemeralTokenStore;

    public ExchangeSwarmTrackerEndpoint(
        InMemorySwarmTrackerRegistry registry,
        IRelayHostingPolicyProvider policyProvider,
        IUdpStunEndpointProvider stunEndpointProvider,
        RelayEphemeralTokenStore ephemeralTokenStore)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _policyProvider = policyProvider ?? throw new ArgumentNullException(nameof(policyProvider));
        _stunEndpointProvider = stunEndpointProvider ?? throw new ArgumentNullException(nameof(stunEndpointProvider));
        _ephemeralTokenStore = ephemeralTokenStore ?? throw new ArgumentNullException(nameof(ephemeralTokenStore));
    }

    public override Task<SwarmAnnounceResponseProto> Announce(
        SwarmAnnounceRequestProto request,
        ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (!policy.IsFeatureEnabled(RelayFeatureFlags.SwarmTracker))
        {
            throw new RpcException(new Status(
                StatusCode.PermissionDenied,
                "SwarmTracker feature is disabled on this relay."));
        }

        var credCheck = _ephemeralTokenStore.ValidateTransferCredential(request.RelayTransferCredential.Span);
        if (credCheck.IsFailure)
        {
            throw new RpcException(new Status(
                StatusCode.PermissionDenied,
                "TRANSFER_CREDENTIAL_INVALID"));
        }

        if (request.SwarmRendezvousId.Length != 32)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "SwarmRendezvousId must be exactly 32 bytes."));
        }

        if (request.EphemeralPeerId.Length != 32)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "EphemeralSwarmPeerId must be exactly 32 bytes."));
        }

        if (request.PeerRole is not (1u or 2u))
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "PeerRole must be 1 (Seeder) or 2 (Leecher)."));
        }

        if (request.PeerKey.Length != 32)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "PeerKey must be exactly 32 bytes."));
        }

        var result = _registry.Announce(
            request.SwarmRendezvousId.Span,
            request.EphemeralPeerId.Span,
            request.PeerKey.Span,
            request.PeerRole,
            policy);

        if (result.IsFailure)
        {
            var code = result.Error.Code switch
            {
                "SWARM_QUOTA_EXCEEDED" or "SWARM_PEER_QUOTA_EXCEEDED" => StatusCode.ResourceExhausted,
                "SWARM_PEER_KEY_MISMATCH" => StatusCode.PermissionDenied,
                _ => StatusCode.InvalidArgument,
            };
            throw new RpcException(new Status(code, result.Error.Description));
        }

        var response = new SwarmAnnounceResponseProto
        {
            SupportsTransferPipe = policy.IsFeatureEnabled(RelayFeatureFlags.TransferPipe)
        };

        foreach (var peerBytes in result.Value)
        {
            response.ActiveEphemeralPeerIds.Add(ByteString.CopyFrom(peerBytes));
        }

        var stunEndpoint = _stunEndpointProvider.BoundEndpoint;
        if (stunEndpoint != null)
        {
            // When the responder binds an unspecified address (0.0.0.0/[::]) the literal
            // bind address is useless to remote callers — omit stun_host so clients fall
            // back to the relay host they already dialed, and still report the port.
            if (!IPAddress.IsLoopback(stunEndpoint.Address) &&
                (stunEndpoint.Address.Equals(IPAddress.Any) || stunEndpoint.Address.Equals(IPAddress.IPv6Any)))
            {
                response.StunPort = (uint)stunEndpoint.Port;
            }
            else
            {
                response.StunHost = stunEndpoint.Address.ToString();
                response.StunPort = (uint)stunEndpoint.Port;
            }
        }

        return Task.FromResult(response);
    }

    public override Task<SwarmUnregisterResponseProto> Unregister(
        SwarmUnregisterRequestProto request,
        ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (!policy.IsFeatureEnabled(RelayFeatureFlags.SwarmTracker))
        {
            throw new RpcException(new Status(
                StatusCode.PermissionDenied,
                "SwarmTracker feature is disabled on this relay."));
        }

        if (request.SwarmRendezvousId.Length != 32 ||
            request.EphemeralPeerId.Length != 32 ||
            request.PeerKey.Length != 32)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "SwarmRendezvousId, EphemeralSwarmPeerId, and PeerKey must each be exactly 32 bytes."));
        }

        // peer_key proves ownership of the peer slot — no transfer credential needed:
        // avoids an authenticated credential RPC on every teardown (temporal
        // de-anonymization) while blocking in-swarm griefing.
        bool removed = _registry.Unregister(
            request.SwarmRendezvousId.Span,
            request.EphemeralPeerId.Span,
            request.PeerKey.Span);
        return Task.FromResult(new SwarmUnregisterResponseProto { Removed = removed });
    }
}
