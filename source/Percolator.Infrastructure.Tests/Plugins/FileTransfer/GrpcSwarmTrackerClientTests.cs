namespace Percolator.Infrastructure.Tests.Plugins.FileTransfer;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Percolator.Apps.FileTransfer.Domain.SwarmCoordination;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Plugins.FileTransfer;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class GrpcSwarmTrackerClientTests
{
    private static readonly RelayEndpoint DeadEndpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", 5199);

    private static GrpcSwarmTrackerClient CreateClient()
        => new(new StubPeerGrpcChannelFactory(), NullLogger<GrpcSwarmTrackerClient>.Instance);

    private static RelayTransferCredential ValidCredential()
        => new(Convert.ToBase64String(new byte[32]), DateTimeOffset.UtcNow.AddMinutes(5));

    [Test]
    public void AnnounceAsync_NullRelayEndpoint_Throws()
    {
        var client = CreateClient();

        var act = () => client.AnnounceAsync(
            SwarmRendezvousId.Generate(),
            EphemeralSwarmPeerId.Generate(),
            SwarmPeerRole.Leecher,
            relayEndpoint: null!,
            ValidCredential()).AsTask();

        act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Test]
    public void AnnounceAsync_NullCredential_Throws()
    {
        var client = CreateClient();

        var act = () => client.AnnounceAsync(
            SwarmRendezvousId.Generate(),
            EphemeralSwarmPeerId.Generate(),
            SwarmPeerRole.Seeder,
            DeadEndpoint,
            transferCredential: null!).AsTask();

        act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Test]
    public void UnregisterAsync_NullRelayEndpoint_Throws()
    {
        var client = CreateClient();

        var act = () => client.UnregisterAsync(
            SwarmRendezvousId.Generate(),
            EphemeralSwarmPeerId.Generate(),
            relayEndpoint: null!).AsTask();

        act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Test]
    public async Task AnnounceAsync_MalformedCredentialToken_ReturnsInvalidTransferCredentialError()
    {
        var client = CreateClient();

        var result = await client.AnnounceAsync(
            SwarmRendezvousId.Generate(),
            EphemeralSwarmPeerId.Generate(),
            SwarmPeerRole.Leecher,
            DeadEndpoint,
            new RelayTransferCredential("not-valid-base64!!", DateTimeOffset.UtcNow.AddMinutes(5)));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_TRANSFER_CREDENTIAL");
    }

    [Test]
    public async Task AnnounceAsync_TrackerUnreachable_ReturnsRpcStatusDomainError_NotThrows()
    {
        // Regression for the original bug: tracker transport failures must surface as
        // DomainResult failures, never as unhandled InvalidOperationException/RpcException.
        var client = CreateClient();

        var result = await client.AnnounceAsync(
            SwarmRendezvousId.Generate(),
            EphemeralSwarmPeerId.Generate(),
            SwarmPeerRole.Leecher,
            DeadEndpoint,
            ValidCredential());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Unavailable");
    }

    [Test]
    public async Task UnregisterAsync_TrackerUnreachable_ReturnsRpcStatusDomainError_NotThrows()
    {
        var client = CreateClient();

        var result = await client.UnregisterAsync(
            SwarmRendezvousId.Generate(),
            EphemeralSwarmPeerId.Generate(),
            DeadEndpoint);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Unavailable");
    }

    private sealed class StubPeerGrpcChannelFactory : IPeerGrpcChannelFactory
    {
        private GrpcChannel? _channel;

        public GrpcChannel GetOrCreateChannel(Uri address, ChannelPoolKind poolKind = ChannelPoolKind.Unauthenticated)
            => _channel ??= GrpcChannel.ForAddress(new Uri($"http://{address.Host}:{address.Port}"));

        public void InvalidateChannel(Uri address, ChannelPoolKind poolKind = ChannelPoolKind.Unauthenticated)
        {
        }

        public int EvictIdleChannels() => 0;
        public int ActiveChannelCount => 0;
        public int GetActiveChannelCount(ChannelPoolKind poolKind) => 0;

        public void Dispose() => _channel?.Dispose();
    }
}
