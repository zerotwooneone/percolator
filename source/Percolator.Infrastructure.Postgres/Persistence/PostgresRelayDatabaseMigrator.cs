namespace Percolator.Infrastructure.Postgres.Persistence;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Percolator.Domain.Delivery.Ports;

/// <summary>
/// Applies the relay schema via EF Core migrations (<see cref="RelationalDatabaseFacadeExtensions.MigrateAsync"/>).
/// Idempotent: a second run on an up-to-date database applies nothing and preserves
/// every existing row. Deliberately does not implement the vault <c>IDatabaseMigrator</c> —
/// that contract demands a SQLCipher <c>IMasterKeyHandle</c> Postgres does not have.
/// </summary>
public sealed class PostgresRelayDatabaseMigrator : IRelayDatabaseMigrator
{
    private readonly IDbContextFactory<PercolatorRelayDbContext> _contextFactory;
    private readonly ILogger<PostgresRelayDatabaseMigrator> _logger;

    public PostgresRelayDatabaseMigrator(
        IDbContextFactory<PercolatorRelayDbContext> contextFactory,
        ILogger<PostgresRelayDatabaseMigrator> logger)
    {
        ArgumentNullException.ThrowIfNull(contextFactory);
        ArgumentNullException.ThrowIfNull(logger);
        _contextFactory = contextFactory;
        _logger = logger;
    }

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var pending = await db.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false);
        var pendingList = pending is ICollection<string> c ? c : new List<string>(pending);
        if (pendingList.Count == 0)
        {
            _logger.LogDebug("Relay database schema is up to date — no pending migrations");
            return;
        }

        _logger.LogInformation("Applying {Count} pending relay schema migrations", pendingList.Count);
        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }
}
