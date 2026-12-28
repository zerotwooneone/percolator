namespace Percolator.Domain.Delivery.Ports;

/// <summary>
/// Applies the relay persistence schema for whichever provider backs the relay host.
/// Parameterless counterpart of the vault <c>IDatabaseMigrator</c> — Postgres has no
/// SQLCipher key handle, so reusing that contract would invite a fake
/// <c>IMasterKeyHandle</c>. Implementations must be idempotent: a second run on an
/// up-to-date database is a no-op that preserves every existing row.
/// </summary>
public interface IRelayDatabaseMigrator
{
    Task MigrateAsync(CancellationToken cancellationToken = default);
}
