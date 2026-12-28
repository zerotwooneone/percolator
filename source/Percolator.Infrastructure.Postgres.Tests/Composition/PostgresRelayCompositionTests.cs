namespace Percolator.Infrastructure.Postgres.Tests.Composition;

using System;
using System.Linq;
using System.Net;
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
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.Infrastructure.Events;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Postgres.DependencyInjection;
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
        provider.GetRequiredService<ILocalIdentityKeyStore>().Should().NotBeNull();
        provider.GetRequiredService<IRelaySigningKeyProvider>().Should().NotBeNull();
        provider.GetRequiredService<IRelayAciIdentityKeyPinRepository>().Should().NotBeNull();
        provider.GetRequiredService<IRelayServerSecretParamsProvider>().Should().NotBeNull();
        provider.GetRequiredService<ILocalRelayAssociationRepository>().Should().NotBeNull();
        provider.GetRequiredService<IPendingMailboxRegistrationRepository>().Should().NotBeNull();
        provider.GetRequiredService<IRelayPreKeyRepository>().Should().NotBeNull();
        provider.GetRequiredService<IRelayProfileRepository>().Should().NotBeNull();
        provider.GetRequiredService<IRelayLedgerRepository>().Should().NotBeNull();
        provider.GetRequiredService<IRelayMailboxCapabilityStore>().Should().NotBeNull();
    }

    [Test]
    public async Task Composition_BothRelayPruners_RegisteredAsHostedServices()
    {
        await using var provider = BuildProvider();
        var hosted = provider.GetServices<IHostedService>().ToArray();

        hosted.Should().Contain(h => h is Maintenance.RelayPreKeyDirectoryPruner);
        hosted.Should().Contain(h => h is Maintenance.RelayProfileSlotPruner);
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
}
