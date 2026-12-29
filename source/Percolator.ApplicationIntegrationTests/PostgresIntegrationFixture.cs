namespace Percolator.ApplicationIntegrationTests;

using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;
using Percolator.Application.Hosting;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Postgres.Persistence;
using Testcontainers.PostgreSql;

/// <summary>
/// One shared Postgres for this assembly's provider-parity slice (§4.2). Resolution
/// order: <c>PERCOLATOR_TEST_POSTGRES_CS</c> (externally managed Postgres — the
/// convention <c>TestRelayServerPostgresSwitchTests</c> already uses) first, else a
/// Testcontainers <c>postgres:17-alpine</c> container. When neither is available,
/// Postgres-gated tests skip themselves via <see cref="RequirePostgres"/> — this
/// fixture deliberately does NOT call <c>Assert.Ignore</c> in
/// <see cref="OneTimeSetUp"/> so the Sqlite-majority suite still runs without Docker.
/// Missing-Docker policy matches the Postgres.Tests fixture: fail loudly on CI,
/// skip locally.
/// </summary>
[SetUpFixture]
public sealed class PostgresIntegrationFixture
{
    private PostgreSqlContainer? _container;

    /// <summary>Validated options for the shared Postgres (loopback TLS opt-in per §3.2), or null when no Postgres is available.</summary>
    public static PostgresRelayStorageOptions? Options { get; private set; }

    /// <summary>Captured startup failure, for diagnostics when <see cref="Options"/> is null.</summary>
    public static string? StartupError { get; private set; }

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        var connString = Environment.GetEnvironmentVariable("PERCOLATOR_TEST_POSTGRES_CS");
        if (!string.IsNullOrWhiteSpace(connString))
        {
            Options = BuildOptions(new NpgsqlConnectionStringBuilder(connString));
        }
        else
        {
            try
            {
                var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
                await container.StartAsync().ConfigureAwait(false);
                _container = container;
                Options = BuildOptions(new NpgsqlConnectionStringBuilder(container.GetConnectionString()));
            }
            catch (Exception ex)
            {
                StartupError = ex.Message;
                Options = null;
                return;
            }
        }

        try
        {
            await ApplyMigrationsAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            StartupError = $"schema migration failed: {ex.Message}";
            Options = null;
        }
    }

    /// <summary>Creates the relay schema once — the same <c>MigrateAsync</c> path
    /// <see cref="ApplyMigrationsStep"/> runs during a real serve boot.</summary>
    private static async Task ApplyMigrationsAsync()
    {
        var options = new DbContextOptionsBuilder<PercolatorRelayDbContext>()
            .UseNpgsql(Options!.BuildConnectionString())
            .Options;
        await using var db = new PercolatorRelayDbContext(options);
        await db.Database.MigrateAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the shared Postgres options, or skips the calling test when no
    /// Postgres is reachable (fails on CI where Docker must be available).
    /// </summary>
    public static PostgresRelayStorageOptions RequirePostgres()
    {
        if (Options is not null)
        {
            return Options;
        }

        var detail = StartupError ?? "PERCOLATOR_TEST_POSTGRES_CS unset and Testcontainers Postgres failed to start.";
        if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Assert.Fail($"Postgres is required on CI for the provider-parity slice: {detail}");
        }
        Assert.Ignore($"Docker/Postgres unavailable — skipping Postgres-backed test: {detail}");
        throw new UnreachableException(); // Assert.Ignore/Assert.Fail never return
    }

    /// <summary>Per-test isolation: wipes all 13 relay tables, preserving schema.</summary>
    public static async Task ResetAsync()
    {
        var options = RequirePostgres();
        await using var connection = new NpgsqlConnection(options.BuildConnectionString());
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "TRUNCATE TABLE relay_prekeys, relay_onetime_prekeys, " +
            "relay_pq_onetime_prekeys, pending_mailbox_registrations, local_relay_associations, " +
            "relay_profile_slots, relay_ledger_epochs, relay_ledger_active_members, " +
            "relay_ledger_pending_members, relay_aci_identity_key_pins, " +
            "relay_mailbox_capabilities, relay_mailbox_authorized_tokens, " +
            "relay_queued_envelopes CASCADE";
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static PostgresRelayStorageOptions BuildOptions(NpgsqlConnectionStringBuilder builder)
    {
        var options = new PostgresRelayStorageOptions
        {
            Host = builder.Host!,
            Port = builder.Port,
            Database = builder.Database!,
            Username = builder.Username!,
            Password = builder.Password!,
            // Stock postgres Testcontainers images boot with ssl=off; the loopback
            // opt-in is the §3.2-sanctioned escape hatch (container binds 127.0.0.1).
            SslMode = SslMode.Disable,
            AllowInsecureLoopback = true,
        };
        options.Validate();
        return options;
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (_container != null)
        {
            await _container.DisposeAsync().ConfigureAwait(false);
        }
    }
}
