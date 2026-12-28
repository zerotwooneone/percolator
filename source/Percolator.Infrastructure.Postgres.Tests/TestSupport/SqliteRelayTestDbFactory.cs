namespace Percolator.Infrastructure.Postgres.Tests.TestSupport;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Percolator.Infrastructure.Persistence;

/// <summary>
/// In-memory Sqlite twin for the contract/parity suite — the shared-cache keeper
/// connection pattern used by <c>SqliteTestDb</c> (no SQLCipher: the parity suite
/// exercises the relay schema, which is identical plaintext on both providers).
/// </summary>
public sealed class SqliteRelayTestDbFactory : IDbContextFactory<PercolatorDbContext>, IDisposable
{
    private readonly SqliteConnection _keeper;
    private readonly DbContextOptions<PercolatorDbContext> _options;

    public SqliteRelayTestDbFactory()
    {
        SQLitePCL.Batteries_V2.Init();
        _keeper = new SqliteConnection("DataSource=file:parity_" + Guid.NewGuid().ToString("N") + "?mode=memory&cache=shared");
        _keeper.Open();

        _options = new DbContextOptionsBuilder<PercolatorDbContext>()
            .UseSqlite(_keeper)
            .Options;

        using var db = new PercolatorDbContext(_options);
        db.Database.EnsureCreated();
    }

    public PercolatorDbContext CreateDbContext() => new(_options);

    public Task<PercolatorDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateDbContext());

    public void Dispose() => _keeper.Dispose();
}
