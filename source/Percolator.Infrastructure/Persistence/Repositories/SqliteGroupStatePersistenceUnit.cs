using Microsoft.EntityFrameworkCore;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Security.Model;

namespace Percolator.Infrastructure.Persistence.Repositories;

public sealed class SqliteGroupStatePersistenceUnit : IGroupStatePersistenceUnit
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqliteGroupStatePersistenceUnit(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task SaveGroupAndCredentialsAsync(
        GroupChannel group,
        GroupCredentials credentials,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(credentials);

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        await SqliteChannelRepository.UpsertGroupAsync(db, group, ct).ConfigureAwait(false);
        await SqliteGroupCredentialsRepository.UpsertCredentialsAsync(db, credentials, ct).ConfigureAwait(false);

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }
}
