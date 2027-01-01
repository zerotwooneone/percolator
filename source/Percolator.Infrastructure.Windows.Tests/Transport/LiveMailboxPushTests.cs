namespace Percolator.Infrastructure.Windows.Tests.Transport;

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Transport.Relay;
using Percolator.Infrastructure.Windows.Security;
using Percolator.PluginSdk;

/// <summary>
/// Real-wire repro for the ~50–60s per-hop mailbox latency observed in the desktop
/// parity suite: envelopes must be pushed to a live subscriber in well under a
/// drain reconcile interval — if delivery falls back to the periodic supervisor
/// path this test fails instead of hiding behind a 60s wait.
/// </summary>
[TestFixture]
[Platform(Include = "Win", Reason = "Requires WindowsSChannelCertificateProvider for TLS 1.3 Kestrel binding.")]
public sealed class LiveMailboxPushTests
{
    private sealed class InMemoryDb : IDisposable
    {
        public SqliteConnection Connection { get; }
        public IDbContextFactory<PercolatorDbContext> ContextFactory { get; }

        public InMemoryDb()
        {
            SQLitePCL.Batteries_V2.Init();
            Connection = new SqliteConnection("Data Source=:memory:");
            Connection.Open();
            var options = new DbContextOptionsBuilder<PercolatorDbContext>().UseSqlite(Connection).Options;
            using var ctx = new PercolatorDbContext(options);
            ctx.Database.EnsureCreated();
            ContextFactory = new Factory(options);
        }

        public void Dispose() => Connection.Dispose();

        private sealed class Factory(DbContextOptions<PercolatorDbContext> options) : IDbContextFactory<PercolatorDbContext>
        {
            public PercolatorDbContext CreateDbContext() => new(options);
        }
    }

    private sealed class StubRelayPreKeyRepository : IRelayPreKeyRepository
    {
        public Task<RelayHostedPreKeyBundle?> GetAsync(RelayDeviceAccountId account, CancellationToken cancellationToken = default)
            => Task.FromResult<RelayHostedPreKeyBundle?>(null);
        public Task<Percolator.Domain.Identities.ValueObjects.PreKeyBundle?> ConsumePreKeyBundleAsync(RelayDeviceAccountId account, CancellationToken cancellationToken = default)
            => Task.FromResult<Percolator.Domain.Identities.ValueObjects.PreKeyBundle?>(null);
        public Task<IReadOnlyList<RelayHostedPreKeyBundle>> GetAllForAccountAsync(PublicIdentityId ownerIdentityId, CancellationToken cancellationToken = default)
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

    private sealed class StubLocalRelayAssociationRepository : ILocalRelayAssociationRepository
    {
        public Task<bool> IsAuthorizedAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task AuthorizeAsync(PublicIdentityId relayIdentityId, PublicIdentityId applicantIdentityId, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class StubPendingMailboxRegistrationRepository : IPendingMailboxRegistrationRepository
    {
        public Task<PendingMailboxRegistration?> GetByApplicantIdentityIdAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default)
            => Task.FromResult<PendingMailboxRegistration?>(null);
        public Task<IReadOnlyList<PendingMailboxRegistration>> GetPendingByRelayIdAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PendingMailboxRegistration>>(Array.Empty<PendingMailboxRegistration>());
        public Task<int> CountPendingByRelayIdAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task<int> PruneStalePendingRegistrationsAsync(PublicIdentityId relayIdentityId, DateTimeOffset requestedBeforeUtc, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task SaveAsync(PendingMailboxRegistration registration, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task UpdateStatusAsync(PublicIdentityId relayIdentityId, PublicIdentityId applicantIdentityId, RegistrationModerationStatus status, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task DeleteByApplicantAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class StubRateLimiter : IAuthenticatedMemberRateLimiter
    {
        public Task<bool> TryConsumeAsync(PublicIdentityId memberIdentityId, string operation, long cost = 1, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task<bool> TryConsumeBatchAsync(IReadOnlyDictionary<PublicIdentityId, long> costs, string operation, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    private sealed class StubRelayServerSecretParamsProvider : IRelayServerSecretParamsProvider
    {
        public Task<Percolator.Domain.Security.ValueObjects.ServerSecretParamsBytes> GetOrCreateAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
            => throw new NotSupportedException("Not used by the delivery-token mailbox path.");
    }

    private sealed class StubSigningKeyProvider : Percolator.Domain.Identities.Ports.IRelaySigningKeyProvider
    {
        private readonly byte[] _priv;
        private readonly IdentityKey _pub;

        public StubSigningKeyProvider(SignalCryptoEngine engine)
        {
            var (p, pub) = engine.GenerateEphemeralKeyPair();
            _priv = p.Span.ToArray();
            p.Zeroize();
            _pub = IdentityKey.FromSpan(pub.Span);
        }

        public Task<Percolator.Domain.Security.ValueObjects.EphemeralPrivateKey?> GetSigningPrivateKeyAsync(PublicIdentityId id, CancellationToken ct = default) =>
            Task.FromResult<Percolator.Domain.Security.ValueObjects.EphemeralPrivateKey?>(
                Percolator.Domain.Security.ValueObjects.EphemeralPrivateKey.FromSpan(_priv));
        public Task<IdentityKey?> GetSigningPublicKeyAsync(PublicIdentityId id, CancellationToken ct = default) =>
            Task.FromResult<IdentityKey?>(_pub);
    }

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

    private static async Task StartOnCanonicalPortAsync(KestrelPeerTransportServer server)
    {
        // Retry-on-bind: PortReservationService reserves each candidate in-process
        // (canonical 5100-5199 range — RelayEndpoint validation rejects port 0),
        // and a probe-release loser simply moves to the next candidate.
        var allocator = new PortReservationService();
        Exception? lastError = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var port = allocator.AllocateAvailablePort();
            try
            {
                await server.StartAsync(IPAddress.Loopback, new PortNumber(port));
                return;
            }
            catch (Exception ex)
            {
                lastError = ex;
                allocator.ReleasePort(port);
            }
        }

        throw new InvalidOperationException(
            "Could not bind a canonical relay port after 5 attempts.", lastError);
    }

    [Test]
    public async Task LiveMailboxPush_DeliversUnder2Seconds_WithoutReconcileTick()
    {
        using var db = new InMemoryDb();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton<ITransportCertificateProvider, WindowsSChannelCertificateProvider>();
        services.AddSingleton<IMailboxNotificationBroker, InMemoryMailboxNotificationBroker>();
        services.AddSingleton<IRelayMailboxCapabilityStore>(sp => new SqliteRelayMailboxCapabilityStore(
            db.ContextFactory,
            new SystemDateTimeProvider(),
            sp.GetRequiredService<IMailboxNotificationBroker>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SqliteRelayMailboxCapabilityStore>.Instance));
        services.AddSingleton<IRelayHostingPolicyProvider>(new RelayHostingPolicyHolder(RelayHostingPolicy.Default));
        services.AddSingleton<IRelayPreKeyRepository, StubRelayPreKeyRepository>();
        services.AddSingleton<ICryptoEngine>(_ => new SignalCryptoEngine(new CryptographyOptions()));
        services.AddSingleton<ILocalRelayAssociationRepository, StubLocalRelayAssociationRepository>();
        services.AddSingleton<IPendingMailboxRegistrationRepository, StubPendingMailboxRegistrationRepository>();
        services.AddSingleton<IAuthenticatedMemberRateLimiter, StubRateLimiter>();
        services.AddSingleton<IPreAuthRateLimiter>(sp => new InMemoryPreAuthRateLimiter(new PreAuthRateLimiterOptions(), sp.GetRequiredService<IDateTimeProvider>()));
        services.AddSingleton<RelayEphemeralTokenStore>();
        services.AddSingleton<NativeSealedSenderAdapter>();
        services.AddSingleton<Percolator.Domain.Delivery.Ports.IZkGroupVerifier, ZkgroupCryptographyService>();
        services.AddSingleton<IRelayServerSecretParamsProvider, StubRelayServerSecretParamsProvider>();
        services.AddSingleton<IRelayProfileRepository, StubRelayProfileRepository>();
        services.AddSingleton<ILocalChunkStore, StubLocalChunkStore>();
        services.AddSingleton(typeof(PublicIdentityId), PublicIdentityId.New());
        services.AddSingleton<Percolator.Domain.Identities.Ports.IRelaySigningKeyProvider>(
            new StubSigningKeyProvider(new SignalCryptoEngine(new CryptographyOptions())));
        services.AddSingleton<Percolator.Infrastructure.Transport.RelayEndpointRateLimiters>();
        services.AddSingleton(new Percolator.Infrastructure.Plugins.BlobStorage.BlobStagingOptions(
            Path.Combine(Path.GetTempPath(), "percolator-staging-" + Guid.NewGuid().ToString("N"))));
        services.AddSingleton<AuthenticatedRelayEndpoint>();
        services.AddSingleton<UnauthenticatedDeliveryEndpoint>();

        var serviceProvider = services.BuildServiceProvider();
        var certProvider = serviceProvider.GetRequiredService<ITransportCertificateProvider>();
        var store = serviceProvider.GetRequiredService<IRelayMailboxCapabilityStore>();

        var ownerId = PublicIdentityId.New();
        var account = new RelayDeviceAccountId(ownerId, DeviceId.Primary);
        var deliveryToken = DeliveryToken.FromSpan(new byte[16]);
        var drainToken = DrainToken.FromSpan(new byte[32]);
        var registrationId = new RegistrationId(1u);
        await store.RegisterDeviceAsync(account, registrationId, deliveryToken, drainToken);

        await using var server = new KestrelPeerTransportServer(certProvider, serviceProvider, new PeerTransportServerOptions());
        await StartOnCanonicalPortAsync(server);
        server.BoundPort.Should().NotBeNull();

        var serverUri = new Uri($"https://127.0.0.1:{server.BoundPort!.Value.Value}");
        using var channelFactory = new PeerGrpcChannelFactory(new PeerGrpcChannelFactoryOptions(), new SystemDateTimeProvider());
        var channel = channelFactory.GetOrCreateChannel(serverUri);

        var mailboxClient = new GrpcRelayMailboxClient(channelFactory, new SystemDateTimeProvider());
        var relayEndpoint = RelayEndpoint.Create($"percolator://127.0.0.1:{server.BoundPort!.Value.Value}").Value!;
        var tokens = new MailboxTokenTriad(ownerId, DeviceId.Primary, deliveryToken, drainToken, registrationId);

        using var streamCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var opened = await mailboxClient.OpenMailboxStreamAsync(relayEndpoint, tokens, streamCts.Token);
        opened.IsSuccess.Should().BeTrue($"stream open failed: {opened.Error.Description}");
        await using var session = opened.Value!;

        var received = new TaskCompletionSource<QueuedMailboxEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pump = Task.Run(async () =>
        {
            await foreach (var env in session.Envelopes.WithCancellation(streamCts.Token))
            {
                received.TrySetResult(env);
            }
        });

        // Stream is established and drained; now enqueue on the real unauthenticated surface.
        var delivery = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(channel);
        var request = new EnqueueMailboxRequestProto
        {
            TargetIdentityId = ByteString.CopyFrom(ownerId.ToByteArray()),
            DeliveryToken = ByteString.CopyFrom(deliveryToken.Span),
            EnvelopeType = 1
        };
        request.DeviceEnvelopes[DeviceId.Primary.Value] = new DeviceEnvelopeProto
        {
            RegistrationId = registrationId.Value,
            Payload = ByteString.CopyFrom(new byte[] { 0xAA, 0xBB })
        };

        var sw = Stopwatch.StartNew();
        var response = await delivery.EnqueueMailboxAsync(request);
        response.Success.Should().BeTrue($"enqueue failed: {response.ErrorMessage}");

        using var arriveCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        QueuedMailboxEnvelope? envelope = null;
        try
        {
            envelope = await received.Task.WaitAsync(arriveCts.Token);
        }
        catch (OperationCanceledException)
        {
            Assert.Fail("Live push did not deliver the envelope within 2s — fell back to reconcile/session-redrain path.");
        }

        sw.Stop();
        envelope.Should().NotBeNull();
        envelope!.Envelope.Ciphertext.ToArray().Should().BeEquivalentTo(new byte[] { 0xAA, 0xBB });
        TestContext.Out.WriteLine($"live push latency: {sw.ElapsedMilliseconds}ms");
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2), $"live push took {sw.ElapsedMilliseconds}ms");
    }

    [Test]
    public async Task IdleMailboxStream_SurvivesBeyondRequestBodyDataRateWindow()
    {
        using var db = new InMemoryDb();

        var services = BuildServices(db);
        var serviceProvider = services.BuildServiceProvider();
        var certProvider = serviceProvider.GetRequiredService<ITransportCertificateProvider>();
        var store = serviceProvider.GetRequiredService<IRelayMailboxCapabilityStore>();

        var ownerId = PublicIdentityId.New();
        var account = new RelayDeviceAccountId(ownerId, DeviceId.Primary);
        var deliveryToken = DeliveryToken.FromSpan(new byte[16]);
        var drainToken = DrainToken.FromSpan(new byte[32]);
        var registrationId = new RegistrationId(1u);
        await store.RegisterDeviceAsync(account, registrationId, deliveryToken, drainToken);

        await using var server = new KestrelPeerTransportServer(certProvider, serviceProvider, new PeerTransportServerOptions());
        await StartOnCanonicalPortAsync(server);

        var serverUri = new Uri($"https://127.0.0.1:{server.BoundPort!.Value.Value}");
        using var channelFactory = new PeerGrpcChannelFactory(new PeerGrpcChannelFactoryOptions(), new SystemDateTimeProvider());
        var channel = channelFactory.GetOrCreateChannel(serverUri);
        var mailboxClient = new GrpcRelayMailboxClient(channelFactory, new SystemDateTimeProvider());
        var relayEndpoint = RelayEndpoint.Create($"percolator://127.0.0.1:{server.BoundPort!.Value.Value}").Value!;
        var tokens = new MailboxTokenTriad(ownerId, DeviceId.Primary, deliveryToken, drainToken, registrationId);

        using var streamCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var opened = await mailboxClient.OpenMailboxStreamAsync(relayEndpoint, tokens, streamCts.Token);
        opened.IsSuccess.Should().BeTrue($"stream open failed: {opened.Error.Description}");
        await using var session = opened.Value!;

        var pumpExited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new TaskCompletionSource<QueuedMailboxEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var env in session.Envelopes.WithCancellation(streamCts.Token))
                {
                    received.TrySetResult(env);
                }
            }
            finally
            {
                pumpExited.TrySetResult(true);
            }
        });

        // Real-wire idle wait: the duplex request stream carries no client traffic, so
        // Kestrel's request-body data-rate limit (default ~240B/s over a seconds-scale
        // window) must not abort an idle stream. 20s clears the observed ~12s kill.
        await Task.Delay(TimeSpan.FromSeconds(20), streamCts.Token);
        pumpExited.Task.IsCompleted.Should().BeFalse(
            "the idle mailbox stream must stay alive beyond Kestrel's data-rate window");

        // Prove the still-open stream still delivers live pushes.
        var delivery = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(channel);
        var request = new EnqueueMailboxRequestProto
        {
            TargetIdentityId = ByteString.CopyFrom(ownerId.ToByteArray()),
            DeliveryToken = ByteString.CopyFrom(deliveryToken.Span),
            EnvelopeType = 1
        };
        request.DeviceEnvelopes[DeviceId.Primary.Value] = new DeviceEnvelopeProto
        {
            RegistrationId = registrationId.Value,
            Payload = ByteString.CopyFrom(new byte[] { 0xCC })
        };

        var response = await delivery.EnqueueMailboxAsync(request);
        response.Success.Should().BeTrue($"enqueue failed: {response.ErrorMessage}");

        try
        {
            var envelope = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
            envelope.Envelope.Ciphertext.ToArray().Should().BeEquivalentTo(new byte[] { 0xCC });
        }
        catch (TimeoutException)
        {
            Assert.Fail("stream was killed during the idle window — envelope only arrived via reconnect/drain fallback.");
        }
    }

    private static ServiceCollection BuildServices(InMemoryDb db)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton<ITransportCertificateProvider, WindowsSChannelCertificateProvider>();
        services.AddSingleton<IMailboxNotificationBroker, InMemoryMailboxNotificationBroker>();
        services.AddSingleton<IRelayMailboxCapabilityStore>(sp => new SqliteRelayMailboxCapabilityStore(
            db.ContextFactory,
            new SystemDateTimeProvider(),
            sp.GetRequiredService<IMailboxNotificationBroker>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SqliteRelayMailboxCapabilityStore>.Instance));
        services.AddSingleton<IRelayHostingPolicyProvider>(new RelayHostingPolicyHolder(RelayHostingPolicy.Default));
        services.AddSingleton<IRelayPreKeyRepository, StubRelayPreKeyRepository>();
        services.AddSingleton<ICryptoEngine>(_ => new SignalCryptoEngine(new CryptographyOptions()));
        services.AddSingleton<ILocalRelayAssociationRepository, StubLocalRelayAssociationRepository>();
        services.AddSingleton<IPendingMailboxRegistrationRepository, StubPendingMailboxRegistrationRepository>();
        services.AddSingleton<IAuthenticatedMemberRateLimiter, StubRateLimiter>();
        services.AddSingleton<IPreAuthRateLimiter>(sp => new InMemoryPreAuthRateLimiter(new PreAuthRateLimiterOptions(), sp.GetRequiredService<IDateTimeProvider>()));
        services.AddSingleton<RelayEphemeralTokenStore>();
        services.AddSingleton<NativeSealedSenderAdapter>();
        services.AddSingleton<Percolator.Domain.Delivery.Ports.IZkGroupVerifier, ZkgroupCryptographyService>();
        services.AddSingleton<IRelayServerSecretParamsProvider, StubRelayServerSecretParamsProvider>();
        services.AddSingleton<IRelayProfileRepository, StubRelayProfileRepository>();
        services.AddSingleton<ILocalChunkStore, StubLocalChunkStore>();
        services.AddSingleton(typeof(PublicIdentityId), PublicIdentityId.New());
        services.AddSingleton<Percolator.Domain.Identities.Ports.IRelaySigningKeyProvider>(
            new StubSigningKeyProvider(new SignalCryptoEngine(new CryptographyOptions())));
        services.AddSingleton<Percolator.Infrastructure.Transport.RelayEndpointRateLimiters>();
        services.AddSingleton(new Percolator.Infrastructure.Plugins.BlobStorage.BlobStagingOptions(
            Path.Combine(Path.GetTempPath(), "percolator-staging-" + Guid.NewGuid().ToString("N"))));
        services.AddSingleton<AuthenticatedRelayEndpoint>();
        services.AddSingleton<UnauthenticatedDeliveryEndpoint>();
        return services;
    }
}
