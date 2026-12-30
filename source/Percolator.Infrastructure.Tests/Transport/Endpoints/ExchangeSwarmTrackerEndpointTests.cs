namespace Percolator.Infrastructure.Tests.Transport.Endpoints;

using System;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Google.Protobuf;
using Grpc.Core;
using NUnit.Framework;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Transport.Relay;

[TestFixture]
public class ExchangeSwarmTrackerEndpointTests
{
    private sealed class StubStunEndpointProvider : IUdpStunEndpointProvider
    {
        public IPEndPoint? BoundEndpoint => null;
        public bool IsRunning => false;
    }

    private static ExchangeSwarmTrackerEndpoint CreateEndpoint(
        RelayEphemeralTokenStore tokenStore,
        InMemorySwarmTrackerRegistry registry,
        RelayFeatureFlags features = RelayFeatureFlags.All)
    {
        var policy = new RelayHostingPolicy(enabledFeatures: features);
        return new ExchangeSwarmTrackerEndpoint(
            registry,
            new RelayHostingPolicyHolder(policy),
            new StubStunEndpointProvider(),
            tokenStore);
    }

    [Test]
    public async Task Unregister_WithoutTransferCredential_IsRejected()
    {
        var timeProvider = new SystemDateTimeProvider();
        var registry = new InMemorySwarmTrackerRegistry(timeProvider);
        var tokenStore = new RelayEphemeralTokenStore(timeProvider);
        var endpoint = CreateEndpoint(tokenStore, registry);

        var act = () => endpoint.Unregister(new SwarmUnregisterRequestProto
        {
            SwarmRendezvousId = ByteString.CopyFrom(new byte[32]),
            EphemeralPeerId = ByteString.CopyFrom(new byte[32])
        }, new TestServerCallContext());

        var ex = await act.Should().ThrowAsync<RpcException>();
        ex.Which.Status.StatusCode.Should().Be(StatusCode.PermissionDenied);
        ex.Which.Status.Detail.Should().Be("TRANSFER_CREDENTIAL_INVALID");
    }

    [Test]
    public async Task Unregister_WithValidTransferCredential_RemovesPeer()
    {
        var timeProvider = new SystemDateTimeProvider();
        var registry = new InMemorySwarmTrackerRegistry(timeProvider);
        var tokenStore = new RelayEphemeralTokenStore(timeProvider);
        var endpoint = CreateEndpoint(tokenStore, registry);

        var credential = tokenStore.IssueTransferCredential().Value!;
        var rendezvous = new byte[32];
        rendezvous[0] = 1;
        var peerId = new byte[32];
        peerId[0] = 2;

        await endpoint.Announce(new SwarmAnnounceRequestProto
        {
            SwarmRendezvousId = ByteString.CopyFrom(rendezvous),
            EphemeralPeerId = ByteString.CopyFrom(peerId),
            PeerRole = 1u,
            RelayTransferCredential = ByteString.CopyFrom(credential.Token)
        }, new TestServerCallContext());

        var response = await endpoint.Unregister(new SwarmUnregisterRequestProto
        {
            SwarmRendezvousId = ByteString.CopyFrom(rendezvous),
            EphemeralPeerId = ByteString.CopyFrom(peerId),
            RelayTransferCredential = ByteString.CopyFrom(credential.Token)
        }, new TestServerCallContext());

        response.Removed.Should().BeTrue();
    }

    [Test]
    public async Task Unregister_WhenSwarmTrackerDisabled_IsDenied()
    {
        var timeProvider = new SystemDateTimeProvider();
        var registry = new InMemorySwarmTrackerRegistry(timeProvider);
        var tokenStore = new RelayEphemeralTokenStore(timeProvider);
        var endpoint = CreateEndpoint(tokenStore, registry, RelayFeatureFlags.PreKeys);

        var act = () => endpoint.Unregister(new SwarmUnregisterRequestProto
        {
            SwarmRendezvousId = ByteString.CopyFrom(new byte[32]),
            EphemeralPeerId = ByteString.CopyFrom(new byte[32])
        }, new TestServerCallContext());

        var ex = await act.Should().ThrowAsync<RpcException>();
        ex.Which.Status.StatusCode.Should().Be(StatusCode.PermissionDenied);
    }
}
