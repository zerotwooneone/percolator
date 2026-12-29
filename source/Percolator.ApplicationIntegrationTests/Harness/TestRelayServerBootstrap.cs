namespace Percolator.ApplicationIntegrationTests.Harness;

using System;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Transport;

/// <summary>
/// Shared provider-resolution for parameterized scenarios: returns the Postgres
/// options (after gating on availability and truncating the shared database) or
/// null for the Sqlite leg. One Postgres database models one relay — callers
/// must not boot two Postgres relays against the shared fixture.
/// </summary>
public static class TestRelayServerBootstrap
{
    /// <summary>
    /// Resolves the <paramref name="provider"/> leg: Sqlite returns null
    /// (in-memory harness provider); Postgres requires and resets the shared
    /// fixture database and returns its options.
    /// </summary>
    public static async Task<PostgresRelayStorageOptions?> ResolvePostgresOptionsAsync(
        RelayPersistenceProvider provider)
    {
        switch (provider)
        {
            case RelayPersistenceProvider.Sqlite:
                return null;
            case RelayPersistenceProvider.Postgres:
                var options = PostgresIntegrationFixture.RequirePostgres();
                await PostgresIntegrationFixture.ResetAsync().ConfigureAwait(false);
                return options;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider), provider, null);
        }
    }
}
