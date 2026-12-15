namespace Percolator.Infrastructure.Tests.Transport.Endpoints;

using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Google.Protobuf;
using Grpc.Core;
using NUnit.Framework;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Tests.Fakes;
using Percolator.Infrastructure.Tests.Plugins.BlobStorage;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Transport.Relay;
using Percolator.PluginSdk;

[TestFixture]
public sealed class UnauthenticatedDeliveryEndpointTests
{
    private sealed class StubPolicyProvider : IRelayHostingPolicyProvider
    {
        public RelayHostingPolicy GetPolicy() => RelayHostingPolicy.Default;
    }

    private sealed class StubChunkStore : ILocalChunkStore
    {
        public ValueTask<bool> HasBlobAsync(BlobId blobId, CancellationToken ct = default) => ValueTask.FromResult(false);
        public ValueTask<System.IO.Stream> OpenReadAsync(BlobId blobId, CancellationToken ct = default) => ValueTask.FromResult<System.IO.Stream>(System.IO.Stream.Null);
        public ValueTask SaveBlobAsync(BlobId blobId, System.IO.Stream data, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask DeleteBlobAsync(BlobId blobId, CancellationToken ct = default) => ValueTask.CompletedTask;
    }

    private sealed class StubServerSecretParamsProvider : IRelayServerSecretParamsProvider
    {
        public Task<ServerSecretParamsBytes> GetOrCreateAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
            => Task.FromResult(ServerSecretParamsBytes.FromBytesOwned(new byte[32]));
    }

    private sealed class SimpleCallContext : ServerCallContext
    {
        protected override string MethodCore => "/percolator.UnauthenticatedDeliveryService/EnqueueMailbox";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "ipv4:127.0.0.1:50000";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);
        protected override Metadata RequestHeadersCore => new();
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore => new();
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new("anonymous", new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<AuthProperty>>());
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotImplementedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }

    private sealed class FixedTime : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private static UnauthenticatedDeliveryEndpoint CreateSut()
    {
        var time = new FixedTime();
        return new UnauthenticatedDeliveryEndpoint(
            new UnauthenticatedDeliveryEndpointTestsFakes.StubProfileRepo(),
            new StubChunkStore(),
            new FakeRelayMailboxCapabilityStore(),
            new RelayMailboxQueue(PublicIdentityId.New()),
            new UnauthenticatedDeliveryEndpointTestsFakes.StubPreKeyRepo(),
            new StubPolicyProvider(),
            new RelayEphemeralTokenStore(time),
            new NativeSealedSenderAdapter(),
            new ZkgroupCryptographyService(),
            new StubServerSecretParamsProvider(),
            time);
    }

    [Test]
    public async Task EnqueueMailbox_MissingDeliveryToken_ThrowsPermissionDenied()
    {
        var sut = CreateSut();
        var request = new EnqueueMailboxRequestProto
        {
            TargetIdentityId = ByteString.CopyFrom(PublicIdentityId.New().ToByteArray()),
            DeliveryToken = ByteString.Empty
        };

        Func<Task> act = () => sut.EnqueueMailbox(request, new SimpleCallContext());

        await act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.PermissionDenied);
    }

    [Test]
    public async Task EnqueueMailbox_WrongLengthDeliveryToken_ThrowsInvalidArgument()
    {
        var sut = CreateSut();
        var request = new EnqueueMailboxRequestProto
        {
            TargetIdentityId = ByteString.CopyFrom(PublicIdentityId.New().ToByteArray()),
            DeliveryToken = ByteString.CopyFrom(new byte[32]) // UAK must be 16 bytes
        };

        Func<Task> act = () => sut.EnqueueMailbox(request, new SimpleCallContext());

        await act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.InvalidArgument);
    }
}
