namespace Percolator.Infrastructure.Persistence;

using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using Percolator.Domain.Common;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Vault;

public sealed class SqliteDatabaseMigrator : IDatabaseMigrator
{
    private readonly PercolatorDbContext _dbContext;
    private readonly ILogger<SqliteDatabaseMigrator> _logger;

    public SqliteDatabaseMigrator(PercolatorDbContext dbContext, ILogger<SqliteDatabaseMigrator> logger)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    /// <remarks>
    /// <paramref name="masterKey"/> is unused: this scoped instance's DbContext is already
    /// key-pinned through the Stage-2 <see cref="SqlCipherPragmaInterceptor"/>.
    /// </remarks>
    public async Task<DomainResult> MigrateAsync(IMasterKeyHandle masterKey, CancellationToken ct = default)
    {
        try
        {
            var pending = _dbContext.Database.GetMigrations();
            if (pending.Any())
            {
                await _dbContext.Database.MigrateAsync(ct);
            }
            else
            {
                await ApplyRetiredTableCleanupAsync(ct);

                // EnsureCreated() cannot be used: it no-ops when ANY table exists, and the
                // vault always contains __percolator_vault written during initialization —
                // so schema would silently never apply. Generate the model DDL and apply it
                // idempotently via CREATE ... IF NOT EXISTS instead.
                var script = _dbContext.Database.GenerateCreateScript();
                var idempotent = Regex.Replace(
                    script,
                    @"CREATE (UNIQUE INDEX|INDEX|TABLE)\s",
                    "CREATE $1 IF NOT EXISTS ");
                await _dbContext.Database.ExecuteSqlRawAsync(idempotent, ct);

                await EnsureMissingColumnsAsync(ct);
            }

            return DomainResult.Success();
        }
        catch (Exception ex)
        {
            return DomainResult.Failure(new DomainError("DATABASE_MIGRATION_FAILED", ex.Message));
        }
    }

    private async Task ApplyRetiredTableCleanupAsync(CancellationToken ct)
    {
        await _dbContext.Database.ExecuteSqlRawAsync("""
            DROP TABLE IF EXISTS "relay_peer_directory";
            DROP TABLE IF EXISTS "relay_rendezvous_entries";
            DROP TABLE IF EXISTS "relay_ledger_role_ciphertexts";
            """, ct);

        var ledgerCols = await GetTableColumnsAsync("relay_ledger_epochs", ct);
        if (HasColumn(ledgerCols, "EncryptedRosterBlob"))
        {
            await _dbContext.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS \"relay_ledger_epochs\";", ct);
        }

        var peerProfileCols = await GetTableColumnsAsync("peer_profiles", ct);
        _logger.LogInformation(
            "peer_profiles schema check: {ColumnCount} columns [{Columns}]",
            peerProfileCols.Count,
            string.Join(",", peerProfileCols.OrderBy(c => c)));
        if (peerProfileCols.Count > 0 && !HasColumn(peerProfileCols, "OwnerIdentityId"))
        {
            _logger.LogWarning(
                "Dropping legacy peer_profiles + peer_profile_snapshots (missing OwnerIdentityId column) — all peer profile data will be lost");
            await _dbContext.Database.ExecuteSqlRawAsync("""
                DROP TABLE IF EXISTS "peer_profiles";
                DROP TABLE IF EXISTS "peer_profile_snapshots";
                """, ct);
        }
    }

    /// <summary>Column-name comparison that treats snake_case and PascalCase as equal —
    /// EF emits snake_case column names while legacy checks were written against PascalCase.</summary>
    private static bool HasColumn(IEnumerable<string> columns, string name)
    {
        var normalized = name.Replace("_", string.Empty);
        return columns.Any(c =>
            string.Equals(c.Replace("_", string.Empty), normalized, StringComparison.OrdinalIgnoreCase));
    }

    private async Task EnsureMissingColumnsAsync(CancellationToken ct)
    {
        var processedTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entityType in _dbContext.Model.GetEntityTypes())
        {
            var tableName = entityType.GetTableName();
            if (string.IsNullOrEmpty(tableName) || !processedTables.Add(tableName))
            {
                continue;
            }

            var existingColumns = await GetTableColumnsAsync(tableName, ct);
            if (existingColumns.Count == 0)
            {
                continue;
            }

            var storeObject = StoreObjectIdentifier.Table(tableName, entityType.GetSchema());
            foreach (var property in entityType.GetProperties())
            {
                var columnName = property.GetColumnName(storeObject);
                if (string.IsNullOrEmpty(columnName) || existingColumns.Contains(columnName))
                {
                    continue;
                }

                var columnType = property.GetColumnType(storeObject);
                var nullOrDefault = BuildNullOrDefaultClause(property, columnName, columnType);
                var sql = $"ALTER TABLE \"{tableName}\" ADD COLUMN \"{columnName}\" {columnType} {nullOrDefault};";
                await _dbContext.Database.ExecuteSqlRawAsync(sql, ct);
                existingColumns.Add(columnName);
            }
        }
    }

    private static string BuildNullOrDefaultClause(IProperty property, string columnName, string columnType)
    {
        if (property.IsNullable)
        {
            return "NULL";
        }

        if (string.Equals(columnName, "ProfileRevision", StringComparison.OrdinalIgnoreCase))
        {
            return "NOT NULL DEFAULT 1";
        }

        var upperType = columnType.ToUpperInvariant();

        if (string.Equals(columnName, "RecipientIdentityId", StringComparison.OrdinalIgnoreCase) &&
            upperType.Contains("TEXT"))
        {
            return "NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000'";
        }
        if (upperType.Contains("INT"))
        {
            return "NOT NULL DEFAULT 0";
        }

        if (upperType.Contains("BLOB"))
        {
            return "NOT NULL DEFAULT X''";
        }

        return "NOT NULL DEFAULT ''";
    }

    private async Task<HashSet<string>> GetTableColumnsAsync(string tableName, CancellationToken ct)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var conn = _dbContext.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose)
        {
            await conn.OpenAsync(ct);
        }

        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                columns.Add(reader.GetString(1));
            }
        }
        finally
        {
            if (shouldClose)
            {
                await conn.CloseAsync();
            }
        }

        return columns;
    }
}
