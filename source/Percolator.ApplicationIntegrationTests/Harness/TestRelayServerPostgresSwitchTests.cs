namespace Percolator.ApplicationIntegrationTests.Harness;

using System;
using System.Threading.Tasks;
using Npgsql;
using NUnit.Framework;
using Percolator.Infrastructure.Postgres;

/// <summary>
/// Provider-switch smoke coverage (§5.5 Phase C): <see cref="TestRelayServer.StartAsync"/>
/// on Postgres composes, migrates, seeds relay secret params, and binds a transport
/// endpoint. Gated on <c>PERCOLATOR_TEST_POSTGRES_CS</c> — ignored when absent so the
/// suite stays Docker-free by default; CI sets it to a Testcontainers-managed Postgres.
/// </summary>
[TestFixture]
public sealed class TestRelayServerPostgresSwitchTests
{
    [Test]
    public async Task StartAsync_OnPostgres_ComposesMigratesAndBinds()
    {
        var connString = Environment.GetEnvironmentVariable("PERCOLATOR_TEST_POSTGRES_CS");
        if (string.IsNullOrWhiteSpace(connString))
        {
            Assert.Ignore("PERCOLATOR_TEST_POSTGRES_CS not set — Postgres provider-switch coverage requires a live instance.");
        }

        var b = new NpgsqlConnectionStringBuilder(connString);
        var options = new PostgresRelayStorageOptions
        {
            Host = b.Host!,
            Port = b.Port,
            Database = b.Database!,
            Username = b.Username!,
            Password = b.Password!,
            SslMode = SslMode.Disable,
            AllowInsecureLoopback = true,
        };

        await using var server = await TestRelayServer.StartAsync(postgresOptions: options);

        server.Endpoint.Should().NotBeNull();
        server.Endpoint.Port.Should().BeGreaterThan(0);
        server.RelayIdentityId.IsValid.Should().BeTrue();
    }
}
