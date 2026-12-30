namespace Percolator.Infrastructure.Tests.Transport.Endpoints;

using System;
using System.IO;
using System.Linq;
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
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Plugins.BlobStorage;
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
    private sealed class StubPolicyProvider(RelayHostingPolicy policy) : IRelayHostingPolicyProvider
    {
        public RelayHostingPolicy GetPolicy() => policy;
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

    private sealed class MutableTime : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private static UnauthenticatedDeliveryEndpoint CreateSut(
        RelayHostingPolicy? policy = null,
        FakeRelayMailboxCapabilityStore? capabilityStore = null)
    {
        var time = new MutableTime();
        var policyProvider = new StubPolicyProvider(policy ?? RelayHostingPolicy.Default);
        return new UnauthenticatedDeliveryEndpoint(
            new UnauthenticatedDeliveryEndpointTestsFakes.StubProfileRepo(),
            new StubChunkStore(),
            capabilityStore ?? new FakeRelayMailboxCapabilityStore(),
            new UnauthenticatedDeliveryEndpointTestsFakes.StubPreKeyRepo(),
            policyProvider,
            new RelayEphemeralTokenStore(time),
            new NativeSealedSenderAdapter(),
            new ZkgroupCryptographyService(),
            new StubServerSecretParamsProvider(),
            time,
            PublicIdentityId.New(),
            new BlobStagingOptions(Path.Combine(Path.GetTempPath(), "percolator-staging-" + Guid.NewGuid().ToString("N"))),
            new InMemoryPreAuthRateLimiter(new PreAuthRateLimiterOptions(), time),
            new RelayEndpointRateLimiters(policyProvider, time));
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

    [Test]
    public async Task EnqueueMailbox_ExceedingMailboxByteQuota_ThrowsResourceExhausted()
    {
        var policy = new RelayHostingPolicy(maxMailboxBytes: 64);
        var capabilityStore = new FakeRelayMailboxCapabilityStore();
        var sut = CreateSut(policy, capabilityStore);
        var targetIdentityId = PublicIdentityId.New();
        var uakBytes = Enumerable.Range(0, 16).Select(i => (byte)(i * 31 + 7)).ToArray();
        await capabilityStore.RegisterDeviceAsync(
            new RelayDeviceAccountId(targetIdentityId, DeviceId.Primary),
            new RegistrationId(42),
            DeliveryToken.FromSpan(uakBytes),
            DrainToken.GenerateRandom());
        var request = new EnqueueMailboxRequestProto
        {
            TargetIdentityId = ByteString.CopyFrom(targetIdentityId.ToByteArray()),
            DeliveryToken = ByteString.CopyFrom(uakBytes)
        };
        request.DeviceEnvelopes[1] = new DeviceEnvelopeProto
        {
            RegistrationId = 42,
            Payload = ByteString.CopyFrom(new byte[128])
        };

        Func<Task> act = () => sut.EnqueueMailbox(request, new SimpleCallContext());

        await act.Should().ThrowAsync<RpcException>()
            .Where(ex => ex.StatusCode == StatusCode.ResourceExhausted);
    }

    [Test]
    public void RelayEphemeralTokenStore_UploadFormToken_IsSingleUse_And_TransferCredential_RespectsTtl()
    {
        var time = new MutableTime();
        var store = new RelayEphemeralTokenStore(time);

        var uploadToken = store.IssueUploadFormToken(1024).Value!;
        store.TryConsumeUploadFormToken(uploadToken, 512).IsSuccess.Should().BeTrue();
        store.TryConsumeUploadFormToken(uploadToken, 512).IsFailure.Should().BeTrue("single-use upload form token must reject replay");

        var transferCred = store.IssueTransferCredential().Value;
        store.ValidateTransferCredential(transferCred.Token).IsSuccess.Should().BeTrue();
        time.UtcNow = transferCred.ExpiresAtUtc.AddSeconds(1);
        store.ValidateTransferCredential(transferCred.Token).IsFailure.Should().BeTrue("expired transfer credential must be rejected");
    }
}
