using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Percolator.Application.Hosting;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities.Ports;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport;
using Percolator.Relay.Adapters.Environment;
using Percolator.Relay.Composition;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Composition;

/// <summary>
/// Composition-level assertions on <see cref="ServeComposition"/> (§4.3): the
/// ordered lifecycle step list, the full serve registration set, and the §3.6
/// framework log clamp — observable on the built host without starting it (no
/// sockets, no DB contact; composition is resolution-only).
/// </summary>
[TestFixture]
public sealed class ServeCompositionTests
{
    private string _dir = null!;
    private ServeBundle _bundle = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"t3a-serve-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _bundle = BuildBundle(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Test]
    public void Compose_LifecycleSteps_RunInDocumentedOrder()
    {
        using var host = Compose();

        var steps = host.Services.GetRequiredService<IReadOnlyList<IRelayLifecycleStep>>();

        steps.Select(s => s.Name).Should().Equal(
            "InitializeBlobRoot",
            "ApplyMigrations",
            "StartHostedServices",
            "ResolveRelayIdentity",
            "StartStunResponder",
            "StartTransport");
    }

    [Test]
    public void Compose_WhenSkipMigrations_OmitsApplyMigrationsStep()
    {
        using var host = Compose(_bundle with { MigrationPolicy = StartupMigrationPolicy.SkipMigrations });

        var steps = host.Services.GetRequiredService<IReadOnlyList<IRelayLifecycleStep>>();

        steps.Select(s => s.Name).Should().Equal(
            "InitializeBlobRoot",
            "StartHostedServices",
            "ResolveRelayIdentity",
            "StartStunResponder",
            "StartTransport");
    }

    [Test]
    public void Compose_WhenSwarmTrackerDisabled_OmitsStunStep()
    {
        var policy = new RelayHostingPolicy(enabledFeatures: RelayFeatureFlags.DefaultCore);
        using var host = Compose(_bundle with { HostingPolicy = policy });

        var steps = host.Services.GetRequiredService<IReadOnlyList<IRelayLifecycleStep>>();

        steps.Select(s => s.Name).Should().Equal(
            "InitializeBlobRoot",
            "ApplyMigrations",
            "StartHostedServices",
            "ResolveRelayIdentity",
            "StartTransport");
    }

    [Test]
    public void Compose_ResolvesFullServeRegistrationSet()
    {
        using var host = Compose();
        var services = host.Services;

        // Lifecycle surface.
        services.GetRequiredService<IReadOnlyList<IRelayLifecycleStep>>();
        services.GetRequiredService<RelayLifecycleContext>();
        services.GetRequiredService<RelayStartupWorkflow>();
        services.GetRequiredService<RelayShutdownWorkflow>();

        // Persistence + root secrets.
        services.GetRequiredService<IRelayDatabaseMigrator>();
        services.GetRequiredService<IRelaySigningKeyProvider>();
        services.GetRequiredService<IRelayServerSecretParamsProvider>();
        services.GetRequiredService<IServerSecretParamsProvider>();

        // Transport / STUN / blob / ops surfaces.
        services.GetRequiredService<IPeerTransportServer>();
        services.GetRequiredService<IStunResponderPort>();
        services.GetRequiredService<IUdpStunEndpointProvider>();
        services.GetRequiredService<ILocalChunkStore>();
        services.GetRequiredService<IBlobRootInitializer>();
        services.GetRequiredService<IRelayOpsSnapshot>();
        services.GetRequiredService<IAuthenticatedMemberRateLimiter>();
        services.GetRequiredService<ITransportCertificateProvider>();
        services.GetRequiredService<IRelayHostingPolicyProvider>();

        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IExchangeRegistrationModerationService>();
    }

    [Test]
    public void Compose_HostedServices_ContainPrunersAndOpsSummaryLogger()
    {
        using var host = Compose();

        var hosted = host.Services.GetServices<IHostedService>().Select(h => h.GetType().Name).ToArray();

        hosted.Should().Contain("RelayPreKeyDirectoryPruner")
            .And.Contain("RelayProfileSlotPruner")
            .And.Contain("RelayQueuedEnvelopePruner")
            .And.Contain("RelayBlobRetentionPruner")
            .And.Contain("RelayOpsSummaryLogger");
    }

    // §3.6 privacy floor: framework categories must never emit at Information —
    // a future host-builder change cannot silently re-enable request/IP logging.
    [TestCase("Microsoft.AspNetCore")]
    [TestCase("Microsoft.AspNetCore.Server.Kestrel")]
    [TestCase("Grpc")]
    [TestCase("Microsoft.EntityFrameworkCore")]
    public void Compose_FrameworkLogCategories_AreClampedBelowInformation(string category)
    {
        using var host = Compose();

        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);

        logger.IsEnabled(LogLevel.Information).Should().BeFalse(
            "{0} must be clamped to Warning+ (§3.6 — Information leaks remote-IP/request metadata)", category);
        logger.IsEnabled(LogLevel.Warning).Should().BeTrue(
            "{0} should still emit warnings", category);
    }

    private IHost Compose(ServeBundle? bundle = null) =>
        ServeComposition.Compose(Host.CreateApplicationBuilder(), bundle ?? _bundle);

    private static ServeBundle BuildBundle(string dir)
    {
        var blobDir = Path.Combine(dir, "blobs");
        Directory.CreateDirectory(blobDir);

        return new ServeBundle(
            Postgres: new PostgresRelayStorageOptions
            {
                Host = "127.0.0.1",
                Port = 5432,
                Database = "relay",
                Username = "svc",
                Password = "unused-in-this-test",
                SslMode = SslMode.Disable,
                AllowInsecureLoopback = true,
            },
            BindEndpoint: ServeBindEndpoint.Parse("127.0.0.1", "5101").Value,
            Stun: new UdpStunResponderOptions { BindAddress = IPAddress.Loopback, Port = 3478 },
            Secrets: WriteSecretFiles(dir),
            IdentityPin: new RelayIdentityPin.Unpinned(),
            HostingPolicy: new RelayHostingPolicy(enabledFeatures: RelayFeatureFlags.All),
            RateLimit: new AuthenticatedMemberRateLimiterOptions(),
            TransportLimits: TransportLimits.Create().Value,
            BlobRoot: WritableDirectoryPath.Create(blobDir).Value,
            BlobLimits: new BlobStoreLimits(4L * 1024 * 1024, TimeSpan.FromDays(1)),
            MigrationPolicy: StartupMigrationPolicy.ApplyMigrations);
    }

    /// <summary>Real key material + zkgroup params — composition runs the real RelaySecretsOptions validation path.</summary>
    private static RelaySecretsOptions WriteSecretFiles(string dir)
    {
        var engine = new SignalCryptoEngine(new CryptographyOptions());
        var (priv, pub) = engine.GenerateEphemeralKeyPair();

        var privPath = Path.Combine(dir, "relay-signing.key");
        var pubPath = Path.Combine(dir, "relay-signing.pub");
        var paramsPath = Path.Combine(dir, "server-secret-params.bin");

        File.WriteAllBytes(privPath, priv.Span.ToArray());
        priv.Dispose();
        File.WriteAllBytes(pubPath, pub.Span.ToArray());
        File.WriteAllBytes(paramsPath, new ZkgroupCryptographyService().GenerateServerSecretParams().Span.ToArray());

        return new RelaySecretsOptions
        {
            SigningPrivateKeyFile = privPath,
            SigningPublicKeyFile = pubPath,
            ServerSecretParamsFile = paramsPath,
        };
    }
}
