using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Percolator.Application.Hosting;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport;
using Percolator.Relay.Adapters.Environment;
using Percolator.Relay.Adapters.Hosting;
using Percolator.Relay.Composition;

namespace Percolator.Relay.Tests.Composition;

/// <summary>
/// Admin-verb provider assertions (§1.1 #5, §4.3): the provider resolves exactly
/// the DB slice + moderation service — and provably contains no secrets, STUN,
/// blob, transport, lifecycle, or hosted-pruner registrations.
/// </summary>
[TestFixture]
public sealed class AdminCompositionTests
{
    [Test]
    public async Task BuildProvider_ResolvesDbSliceAndModeration()
    {
        var provider = AdminComposition.BuildProvider(BuildBundle());

        provider.GetRequiredService<IRelayDatabaseMigrator>();
        provider.GetRequiredService<IPendingMailboxRegistrationRepository>();

        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IExchangeRegistrationModerationService>();

        await provider.DisposeAsync();
    }

    [Test]
    public async Task BuildProvider_ContainsNoHostedPruners()
    {
        var provider = AdminComposition.BuildProvider(BuildBundle());

        provider.GetServices<IHostedService>().Should().BeEmpty(
            "admin is a cold-path one-shot — pruners are excluded at registration, not merely never started");

        await provider.DisposeAsync();
    }

    [Test]
    public async Task BuildProvider_ContainsNoServeOnlyRegistrations()
    {
        var provider = AdminComposition.BuildProvider(BuildBundle());

        // Root-secret surface — admin never reads private-key material.
        provider.GetService<IRelaySigningKeyProvider>().Should().BeNull();
        provider.GetService<IRelayServerSecretParamsProvider>().Should().BeNull();
        provider.GetService<IServerSecretParamsProvider>().Should().BeNull();
        provider.GetService<RelaySecretsOptions>().Should().BeNull();

        // STUN / transport surface — admin binds no sockets.
        provider.GetService<IStunResponderPort>().Should().BeNull();
        provider.GetService<IUdpStunEndpointProvider>().Should().BeNull();
        provider.GetService<UdpStunResponderService>().Should().BeNull();
        provider.GetService<IPeerTransportServer>().Should().BeNull();
        provider.GetService<KestrelPeerTransportServer>().Should().BeNull();
        provider.GetService<PeerTransportServerOptions>().Should().BeNull();

        // Blob surface.
        provider.GetService<ILocalChunkStore>().Should().BeNull();
        provider.GetService<IBlobRootInitializer>().Should().BeNull();

        // Lifecycle + ops surface — admin runs no workflows.
        provider.GetService<IReadOnlyList<IRelayLifecycleStep>>().Should().BeNull();
        provider.GetService<RelayLifecycleContext>().Should().BeNull();
        provider.GetService<RelayStartupWorkflow>().Should().BeNull();
        provider.GetService<RelayShutdownWorkflow>().Should().BeNull();
        provider.GetService<IHostLifetimePort>().Should().BeNull();
        provider.GetService<IRelayOpsSnapshot>().Should().BeNull();
        provider.GetService<RelayOpsSummaryLogger>().Should().BeNull();

        await provider.DisposeAsync();
    }

    private static AdminBundle BuildBundle() => new(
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
        RelayIdentityId: PublicIdentityId.New());
}
