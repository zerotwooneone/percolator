namespace Percolator.Infrastructure.Postgres.Tests.TestSupport;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Postgres.Persistence;

/// <summary>
/// Plain (unpooled) <see cref="IDbContextFactory{T}"/> for tests — mirrors what
/// <c>AddDbContextFactory</c> produces without standing up a service provider.
/// </summary>
public sealed class PostgresRelayTestDbFactory : IDbContextFactory<PercolatorRelayDbContext>
{
    private readonly DbContextOptions<PercolatorRelayDbContext> _options;

    public PostgresRelayTestDbFactory(PostgresRelayStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = new DbContextOptionsBuilder<PercolatorRelayDbContext>()
            .UseNpgsql(options.BuildConnectionString())
            .Options;
    }

    public PercolatorRelayDbContext CreateDbContext() => new(_options);

    public Task<PercolatorRelayDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateDbContext());
}
