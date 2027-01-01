namespace Percolator.Infrastructure.Windows.Tests.Transport;

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Windows.Security;
using Percolator.Infrastructure.Windows.Tests.Fakes;
using Percolator.PluginSdk;

[TestFixture]
[Platform(Include = "Win", Reason = "Windows-specific round-trip test validating WindowsSChannelCertificateProvider with Kestrel and SChannel TLS 1.3.")]
public sealed class WindowsPeerGrpcTofuRoundTripTests
{
    private sealed class StubRelayProfileRepository : IRelayProfileRepository
    {
        public ValueTask<RelayHostedProfileSlot?> GetSlotAsync(BlindedProfileLocator locator, CancellationToken ct = default)
            => ValueTask.FromResult<RelayHostedProfileSlot?>(null);

        public ValueTask<DomainResult> SaveSlotAsync(RelayHostedProfileSlot slot, CancellationToken ct = default)
            => ValueTask.FromResult(DomainResult.Success());

        public ValueTask<DomainResult> DeleteSlotAsync(BlindedProfileLocator locator, ProfileWriteToken writeToken, CancellationToken ct = default)
            => ValueTask.FromResult(DomainResult.Success());

        public ValueTask<int> PruneExpiredAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
            => ValueTask.FromResult(0);
    }

    private sealed class StubRelayPreKeyRepository : IRelayPreKeyRepository
    {
        public Task<RelayHostedPreKeyBundle?> GetAsync(RelayDeviceAccountId account, CancellationToken cancellationToken = default)
            => Task.FromResult<RelayHostedPreKeyBundle?>(null);

        public Task<PreKeyBundle?> ConsumePreKeyBundleAsync(RelayDeviceAccountId account, CancellationToken cancellationToken = default)
            => Task.FromResult<PreKeyBundle?>(null);

        public Task<IReadOnlyList<RelayHostedPreKeyBundle>> GetAllForAccountAsync(Percolator.Domain.Identities.PublicIdentityId ownerIdentityId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<RelayHostedPreKeyBundle>>(Array.Empty<RelayHostedPreKeyBundle>());

        public Task<bool> HasActivePreKeyAsync(RelayDeviceAccountId account, CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        public Task SaveAsync(RelayHostedPreKeyBundle bundle, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task DeleteAsync(RelayDeviceAccountId account, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<int> PruneExpiredAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
            => Task.FromResult(0);

        public Task<bool> IsIdentityKeyHostedAsync(Percolator.Domain.Identities.ValueObjects.IdentityKey identityKey, CancellationToken cancellationToken = default)
            => Task.FromResult(false);
    }

    private sealed class StubLocalChunkStore : ILocalChunkStore
    {
        public ValueTask<bool> HasBlobAsync(BlobId blobId, CancellationToken ct = default)
            => ValueTask.FromResult(false);

        public ValueTask<Stream> OpenReadAsync(BlobId blobId, CancellationToken ct = default)
            => throw new FileNotFoundException();

        public ValueTask SaveBlobAsync(BlobId blobId, Stream contentStream, CancellationToken ct = default)
            => ValueTask.CompletedTask;

        public ValueTask DeleteBlobAsync(BlobId blobId, CancellationToken ct = default)
            => ValueTask.CompletedTask;
    }

    private sealed class StubRelayServerSecretParamsProvider : Percolator.Infrastructure.Security.IRelayServerSecretParamsProvider
    {
        public Task<Percolator.Domain.Security.ValueObjects.ServerSecretParamsBytes> GetOrCreateAsync(
            Percolator.Domain.Identities.PublicIdentityId relayIdentityId,
            CancellationToken ct = default) =>
            throw new NotSupportedException("Not used in TLS 1.3 EnqueueMailbox round-trip test.");
    }

    [Test]
    [CancelAfter(30_000)]
    public async Task KestrelPeerTransportServer_WithWindowsSChannelProvider_SuccessfullyCompletesTls13HandshakeAndGrpcCall(CancellationToken cancellationToken)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton<IPreAuthRateLimiter>(
            new InMemoryPreAuthRateLimiter(new PreAuthRateLimiterOptions(), new SystemDateTimeProvider()));
        services.AddSingleton<ITransportCertificateProvider, WindowsSChannelCertificateProvider>();
        services.AddSingleton<IRelayProfileRepository, StubRelayProfileRepository>();
        services.AddSingleton<IRelayPreKeyRepository, StubRelayPreKeyRepository>();
        services.AddSingleton<ILocalChunkStore, StubLocalChunkStore>();
        services.AddSingleton<IRelayMailboxCapabilityStore, FakeRelayMailboxCapabilityStore>();
        services.AddSingleton<IRelayHostingPolicyProvider>(new RelayHostingPolicyHolder(RelayHostingPolicy.Default));
        services.AddSingleton<NativeSealedSenderAdapter>();
        services.AddSingleton<Percolator.Infrastructure.Transport.Relay.RelayEphemeralTokenStore>();
        services.AddSingleton<Percolator.Domain.Delivery.Ports.IZkGroupVerifier, Percolator.Infrastructure.Security.ZkgroupCryptographyService>();
        services.AddSingleton<Percolator.Infrastructure.Security.IRelayServerSecretParamsProvider, StubRelayServerSecretParamsProvider>();
        services.AddSingleton(typeof(Percolator.Domain.Identities.PublicIdentityId), Percolator.Domain.Identities.PublicIdentityId.New());
        services.AddSingleton<Percolator.Infrastructure.Transport.RelayEndpointRateLimiters>();
        services.AddSingleton(new Percolator.Infrastructure.Plugins.BlobStorage.BlobStagingOptions(
            Path.Combine(Path.GetTempPath(), "percolator-staging-" + Guid.NewGuid().ToString("N"))));
        services.AddSingleton<UnauthenticatedDeliveryEndpoint>();

        var serviceProvider = services.BuildServiceProvider();
        var certProvider = serviceProvider.GetRequiredService<ITransportCertificateProvider>();

        var ownerId = Percolator.Domain.Identities.PublicIdentityId.New();
        var account = new RelayDeviceAccountId(ownerId, DeviceId.Primary);
        var deliveryToken = DeliveryToken.FromSpan(new byte[16]);
        var drainToken = DrainToken.FromSpan(new byte[32]);
        var store = serviceProvider.GetRequiredService<IRelayMailboxCapabilityStore>();
        await store.RegisterDeviceAsync(account, new RegistrationId(1u), deliveryToken, drainToken);

        await using var server = new KestrelPeerTransportServer(certProvider, serviceProvider, new PeerTransportServerOptions());

        await server.StartAsync(IPAddress.Loopback, new PortNumber(0));

        server.IsRunning.Should().BeTrue();
        server.BoundPort.Should().NotBeNull();
        server.BoundPort!.Value.Value.Should().BeGreaterThan(0);

        using var channelFactory = new PeerGrpcChannelFactory(new PeerGrpcChannelFactoryOptions(), new SystemDateTimeProvider());
        var serverUri = new Uri($"https://127.0.0.1:{server.BoundPort.Value.Value}");
        var channel = channelFactory.GetOrCreateChannel(serverUri);

        var client = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(channel);

        var request = new EnqueueMailboxRequestProto
        {
            TargetIdentityId = ByteString.CopyFrom(ownerId.ToByteArray()),
            DeliveryToken = ByteString.CopyFrom(deliveryToken.Span),
            EnvelopeType = 1
        };
        request.DeviceEnvelopes[DeviceId.Primary.Value] = new DeviceEnvelopeProto
        {
            RegistrationId = 1u,
            Payload = ByteString.CopyFrom(new byte[] { 0x01, 0x02, 0x03 })
        };

        var response = await client.EnqueueMailboxAsync(request).ResponseAsync.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        response.Should().NotBeNull();
        response.Success.Should().BeTrue();

        await server.StopAsync();
        server.IsRunning.Should().BeFalse();
        server.BoundPort.Should().BeNull();
    }
}
