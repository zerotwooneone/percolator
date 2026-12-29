namespace Percolator.ApplicationIntegrationTests.Harness;

using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Percolator.Application.Hosting;
using Percolator.Domain.Identities.Ports;

/// <summary>
/// Provider-switch smoke coverage (§5.5 Phase C): <see cref="TestRelayServer.StartAsync"/>
/// on Postgres composes, migrates, loads root secrets from the real file boundary
/// (zero <see cref="ILocalIdentityKeyStore"/> per INV-PG-OPERATIONAL-SCHEMA-ONLY),
/// and binds a transport endpoint. Consumes the shared
/// <see cref="PostgresIntegrationFixture"/> (external
/// <c>PERCOLATOR_TEST_POSTGRES_CS</c> else Testcontainers), skipping only when no
/// Postgres is reachable.
/// </summary>
[TestFixture]
public sealed class TestRelayServerPostgresSwitchTests
{
    [Test]
    public async Task StartAsync_OnPostgres_ComposesMigratesAndBinds()
    {
        var options = PostgresIntegrationFixture.RequirePostgres();
        await PostgresIntegrationFixture.ResetAsync().ConfigureAwait(false);

        await using var server = await TestRelayServer.StartAsync(postgresOptions: options);

        server.Endpoint.Should().NotBeNull();
        server.Endpoint.Port.Should().BeGreaterThan(0);
        server.RelayIdentityId.IsValid.Should().BeTrue();

        // INV-PG-OPERATIONAL-SCHEMA-ONLY: a Postgres relay has no local identity
        // key store — signing keys load from the mounted secret files.
        server.Services.GetService<ILocalIdentityKeyStore>().Should().BeNull(
            "the Postgres composition must not register a local identity key store");

        // ServeComposition parity: the ops-snapshot port resolves over the live
        // in-memory components.
        server.Services.GetRequiredService<IRelayOpsSnapshot>().Capture().Should().NotBeNull();
    }
}
