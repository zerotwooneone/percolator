namespace Percolator.Infrastructure.Vault;

using System;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Percolator.Domain.Security.Ports;

public sealed class SqlCipherPragmaInterceptor : DbConnectionInterceptor
{
    private const string CipherMemorySecurityPragma = "PRAGMA cipher_memory_security = ON;";
    private const string StandardWalPragmas = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";

    private readonly IMasterKeyHandle _keyHandle;
    private readonly VaultStorageOptions _options;

    // Keying + pragmas are per-native-handle settings: Microsoft.Data.Sqlite pooling reopens
    // the same underlying sqlite3* on every DbContext open, so apply them exactly once per
    // native handle. Weak keys die with the wrapper — SqliteConnection.ClearAllPools()
    // (invoked on lock/teardown in SqlCipherDatabaseUnlockCoordinator) closes pooled handles,
    // so a lock → unlock cycle re-keys fresh wrappers automatically.
    private readonly ConditionalWeakTable<SQLitePCL.sqlite3, object> _configuredHandles = new();
    private static readonly object ConfiguredSentinel = new();

    public SqlCipherPragmaInterceptor(IMasterKeyHandle keyHandle, VaultStorageOptions options)
    {
        _keyHandle = keyHandle ?? throw new ArgumentNullException(nameof(keyHandle));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (connection is SqliteConnection sqliteConn)
        {
            if (IsAlreadyConfigured(sqliteConn))
            {
                return;
            }

            using var cmd = sqliteConn.CreateCommand();

            if (_options.UseEncryption)
            {
                cmd.CommandText = CipherMemorySecurityPragma;
                cmd.ExecuteNonQuery();

                _keyHandle.ApplyKeyToConnection(sqliteConn);
            }

            cmd.CommandText = StandardWalPragmas;
            cmd.ExecuteNonQuery();

            // Mark configured only after key + pragmas succeed so a failed key/canary probe
            // never leaves an unkeyed handle recorded as configured.
            MarkConfigured(sqliteConn);
        }
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        if (connection is SqliteConnection sqliteConn)
        {
            if (IsAlreadyConfigured(sqliteConn))
            {
                return;
            }

            await using var cmd = sqliteConn.CreateCommand();

            if (_options.UseEncryption)
            {
                cmd.CommandText = CipherMemorySecurityPragma;
                await cmd.ExecuteNonQueryAsync(cancellationToken);

                _keyHandle.ApplyKeyToConnection(sqliteConn);
            }

            cmd.CommandText = StandardWalPragmas;
            await cmd.ExecuteNonQueryAsync(cancellationToken);

            MarkConfigured(sqliteConn);
        }
    }

    private bool IsAlreadyConfigured(SqliteConnection connection)
    {
        var handle = connection.Handle;
        return handle is not null && _configuredHandles.TryGetValue(handle, out _);
    }

    private void MarkConfigured(SqliteConnection connection)
    {
        var handle = connection.Handle;
        if (handle is not null)
        {
            _configuredHandles.AddOrUpdate(handle, ConfiguredSentinel);
        }
    }
}
