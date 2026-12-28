namespace Percolator.Infrastructure.Postgres.Tests.Composition;

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Microsoft.Extensions.Logging;
using Percolator.Application.Hosting;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.Infrastructure.Events;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Postgres.DependencyInjection;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Transport.Relay;
using Percolator.PluginSdk.Events;

/// <summary>
/// Tier-1 DI composition smoke tests (§4.2 DI composition): the relay-host
/// composition <c>AddPercolatorRelayServer</c> + <c>AddPercolatorRelayPostgresPersistence</c>
/// resolves every endpoint and infrastructure service under scope validation, and
/// client-only ports are unregistered. No database is contacted — resolution only.
/// </summary>
[TestFixture]
public sealed class PostgresRelayCompositionTests
{
    private static PostgresRelayStorageOptions TestOptions() => new()
    {
        Host = "127.0.0.1",
        Port = 5432,
        Database = "relay",
        Username = "svc",
        Password = "unused-in-this-test",
        SslMode = SslMode.Disable,
        AllowInsecureLoopback = true,
    };

    private static ServiceProvider BuildProvider()
    {
        var relayIdentityId = PublicIdentityId.New();
        var services = new ServiceCollection();

        // Host-level registrations the endpoints depend on (mirrors the relay
        // composition minus its Sqlite persistence, which the Postgres slice replaces).
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton<ITransportCertificateProvider, InMemoryTransportCertificateProvider>();
        services.AddSingleton<IRelayHostingPolicyProvider>(
            new RelayHostingPolicyHolder(RelayHostingPolicy.Default));
        services.AddSingleton(new AuthenticatedMemberRateLimiterOptions());
        services.AddSingleton<IAuthenticatedMemberRateLimiter, InMemoryAuthenticatedMemberRateLimiter>();
        services.AddSingleton(new CryptographyOptions());
        services.AddSingleton<ICryptoEngine, SignalCryptoEngine>();
        services.AddScoped<IExchangeRegistrationModerationService, ExchangeRegistrationModerationService>();
        services.AddSingleton<ILocalChunkStore>(
            new LocalFileChunkStore(Path.Combine(Path.GetTempPath(), "perc-test-chunks", Guid.NewGuid().ToString("N"))));
        services.AddSingleton(new UdpStunResponderOptions { BindAddress = IPAddress.Loopback, Port = 0 });
        services.AddSingleton<UdpStunResponderService>();
        services.AddSingleton<IUdpStunEndpointProvider>(sp => sp.GetRequiredService<UdpStunResponderService>());

        services.AddSingleton<InMemoryEventBus>();
        services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<InMemoryEventBus>());
        services.AddSingleton<IEventPublisher>(sp => sp.GetRequiredService<InMemoryEventBus>());
        services.AddSingleton<IEventSubscriber>(sp => sp.GetRequiredService<InMemoryEventBus>());

        services.AddPercolatorRelayServer(relayIdentityId);
        services.AddPercolatorRelayPostgresPersistence(TestOptions());

        // Root secrets are not part of the Postgres surface (D-6): the composition
        // root supplies them — AddConfigFileRelaySecrets in production, doubles here.
        services.AddSingleton<IRelaySigningKeyProvider>(_ => new InMemoryRelaySigningKeyProvider());
        services.AddSingleton<IRelayServerSecretParamsProvider>(_ => new InMemoryRelayServerSecretParamsProvider());

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });
    }

    [Test]
    public async Task Composition_AllFiveEndpoints_ResolveInScope()
    {
        await using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;

        sp.GetRequiredService<AuthenticatedRelayEndpoint>().Should().NotBeNull();
        sp.GetRequiredService<UnauthenticatedDeliveryEndpoint>().Should().NotBeNull();
        sp.GetRequiredService<AnonymousGroupRelayEndpoint>().Should().NotBeNull();
        sp.GetRequiredService<ExchangeSwarmTrackerEndpoint>().Should().NotBeNull();
        sp.GetRequiredService<ExchangeTransferPipeEndpoint>().Should().NotBeNull();
    }

    [Test]
    public async Task Composition_AllRelayPorts_Resolve()
    {
        await using var provider = BuildProvider();

        provider.GetRequiredService<IRelayDatabaseMigrator>().Should()
            .BeOfType<Percolator.Infrastructure.Postgres.Persistence.PostgresRelayDatabaseMigrator>();
        provider.GetService<ILocalIdentityKeyStore>().Should().BeNull(
            "Postgres relays hold zero private key material — the vault identity-key store is Sqlite-only");
        provider.GetRequiredService<IRelaySigningKeyProvider>().Should().NotBeNull();
        provider.GetRequiredService<IRelayAciIdentityKeyPinRepository>().Should().NotBeNull();
        provider.GetRequiredService<IRelayServerSecretParamsProvider>().Should().NotBeNull();
        provider.GetRequiredService<ILocalRelayAssociationRepository>().Should().NotBeNull();
        provider.GetRequiredService<IPendingMailboxRegistrationRepository>().Should().NotBeNull();
        provider.GetRequiredService<IRelayPreKeyRepository>().Should().NotBeNull();
        provider.GetRequiredService<IRelayProfileRepository>().Should().NotBeNull();
        provider.GetRequiredService<IRelayLedgerRepository>().Should().NotBeNull();
        provider.GetRequiredService<IRelayMailboxCapabilityStore>().Should().NotBeNull();
        provider.GetRequiredService<IMailboxNotificationBroker>().Should().NotBeNull();
    }

    [Test]
    public async Task Composition_RelayPruners_RegisteredAsHostedServices()
    {
        await using var provider = BuildProvider();
        var hosted = provider.GetServices<IHostedService>().ToArray();

        hosted.Should().Contain(h => h is Maintenance.RelayPreKeyDirectoryPruner);
        hosted.Should().Contain(h => h is Maintenance.RelayProfileSlotPruner);
        hosted.Should().Contain(h => h is Maintenance.RelayQueuedEnvelopePruner);
    }

    [Test]
    public async Task Composition_ClientOnlyPorts_FailFast_Unregistered()
    {
        await using var provider = BuildProvider();

        // Client-side vault/session ports must not exist on a Postgres relay host —
        // resolving them fails fast (GetService returns null → GetRequiredService throws).
        provider.GetService<IRatchetSessionRepository>().Should().BeNull();
        Assert.Throws<InvalidOperationException>(
            () => provider.GetRequiredService<IRatchetSessionRepository>());
    }

    [Test]
    public void Composition_InvalidOptions_FailFastAtRegistration()
    {
        var services = new ServiceCollection();
        var bad = TestOptions();
        bad.SslMode = SslMode.Disable;
        bad.AllowInsecureLoopback = false; // loopback host but opt-in withdrawn → reject

        Assert.Throws<InvalidOperationException>(
            () => services.AddPercolatorRelayPostgresPersistence(bad));
    }

    [Test]
    public async Task AddConfigFileRelaySecrets_EndToEnd_ResolvesProviders()
    {
        // The extension is the production root-secret path (§3.2): exercise it
        // against real temp files so it is not dead code.
        var dir = Path.Combine(Path.GetTempPath(), "perc-relay-secrets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var engine = new SignalCryptoEngine(new CryptographyOptions());
            var (priv, pub) = engine.GenerateEphemeralKeyPair();
            var privPath = Path.Combine(dir, "relay-signing.key");
            var pubPath = Path.Combine(dir, "relay-signing.pub");
            var paramsPath = Path.Combine(dir, "server-secret-params.bin");
            await File.WriteAllBytesAsync(privPath, priv.Span.ToArray());
            priv.Dispose();
            var pubBytes = pub.Span.ToArray();
            await File.WriteAllBytesAsync(pubPath, pubBytes);
            // Base64-encoded params — exercises the structural decode path (a
            // base64 blob fits the raw 1–4096 window, so length alone is ambiguous).
            var realParams = new ZkgroupCryptographyService().GenerateServerSecretParams();
            await File.WriteAllBytesAsync(paramsPath,
                System.Text.Encoding.UTF8.GetBytes(Convert.ToBase64String(realParams.Span.ToArray())));

            var identityKey = IdentityKey.FromSpan(pubBytes);
            var expectedId = Percolator.Domain.Delivery.Model.RelayRegistration.DeriveRelayIdentityId(identityKey);
            var services = new ServiceCollection();
            services.AddConfigFileRelaySecrets(new RelaySecretsOptions
            {
                SigningPrivateKeyFile = privPath,
                SigningPublicKeyFile = pubPath,
                ServerSecretParamsFile = paramsPath,
                ExpectedRelayIdentityId = expectedId,
            });

            await using var provider = services.BuildServiceProvider();
            var keys = provider.GetRequiredService<IRelaySigningKeyProvider>();
            var returnedPub = await keys.GetSigningPublicKeyAsync(expectedId);
            returnedPub!.Span.ToArray().Should().Equal(pubBytes);
            using var returnedPriv = await keys.GetSigningPrivateKeyAsync(expectedId);
            returnedPriv.Should().NotBeNull();
            (await keys.GetSigningPublicKeyAsync(PublicIdentityId.New())).Should().BeNull(
                "a different relay identity must not receive key material");

            var serverParams = provider.GetRequiredService<IRelayServerSecretParamsProvider>();
            var paramsBytes = await serverParams.GetOrCreateAsync(expectedId);
            paramsBytes.Span.ToArray().Should().Equal(realParams.Span.ToArray());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
