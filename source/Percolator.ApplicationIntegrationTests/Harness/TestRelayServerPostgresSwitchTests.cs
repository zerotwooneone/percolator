namespace Percolator.ApplicationIntegrationTests.Harness;

using System.Threading.Tasks;
using NUnit.Framework;

/// <summary>
/// Provider-switch smoke coverage (§5.5 Phase C): <see cref="TestRelayServer.StartAsync"/>
/// on Postgres composes, migrates, seeds relay secret params, and binds a transport
/// endpoint. Consumes the shared <see cref="PostgresIntegrationFixture"/> (external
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
    }
}
