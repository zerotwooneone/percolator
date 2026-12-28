namespace Percolator.Infrastructure.Postgres.Tests;

using System;
using System.Threading.Tasks;
using Npgsql;
using NUnit.Framework;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;
using Testcontainers.PostgreSql;

/// <summary>
/// One shared Postgres container per test assembly (§4.1 Tier 2/3). The schema is
/// applied once via the real migrator; each Postgres fixture truncates all 16 relay
/// tables in per-test isolation — never a container per fixture.
/// Missing-Docker policy: fail loudly on CI, skip with a clear message locally.
/// </summary>
[SetUpFixture]
public sealed class PostgresFixture
{
    private PostgreSqlContainer? _container;

    /// <summary>Validated options for the shared container (loopback TLS opt-in per §3.2).</summary>
    public static PostgresRelayStorageOptions Options { get; private set; } = null!;

    /// <summary>Shared context factory over the container — adapters are stateless over it.</summary>
    public static PostgresRelayTestDbFactory ContextFactory { get; private set; } = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        PostgreSqlContainer container;
        try
        {
            container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await container.StartAsync().ConfigureAwait(false);
            _container = container;
        }
        catch (Exception ex)
        {
            if (string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Fail($"Postgres Testcontainers failed to start on CI (Docker must be available): {ex}");
            }
            Assert.Ignore($"Docker unavailable — skipping Postgres-backed tests: {ex.Message}");
            return;
        }

        var builder = new NpgsqlConnectionStringBuilder(container.GetConnectionString());
        Options = new PostgresRelayStorageOptions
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
        Options.Validate();

        ContextFactory = new PostgresRelayTestDbFactory(Options);

        await new Persistence.PostgresRelayDatabaseMigrator(
                ContextFactory,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<Persistence.PostgresRelayDatabaseMigrator>.Instance)
            .MigrateAsync()
            .ConfigureAwait(false);
    }

    /// <summary>Per-test isolation: wipes all 16 relay tables, preserving schema.</summary>
    public static async Task ResetAsync()
    {
        await using var connection = new NpgsqlConnection(Options.BuildConnectionString());
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "TRUNCATE TABLE vault_identity_keys, relay_prekeys, relay_onetime_prekeys, " +
            "relay_pq_onetime_prekeys, pending_mailbox_registrations, local_relay_associations, " +
            "relay_profile_slots, relay_ledger_epochs, relay_ledger_active_members, " +
            "relay_ledger_pending_members, relay_server_secret_params, relay_aci_identity_key_pins, " +
            "relay_mailbox_bindings, relay_mailbox_capabilities, relay_mailbox_authorized_tokens, " +
            "relay_queued_envelopes CASCADE";
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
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
