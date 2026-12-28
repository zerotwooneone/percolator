// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Domain.Channels.ValueObjects;

/// <summary>
/// SQLite implementation of <see cref="IGroupEpochQueryService"/> — projects
/// <see cref="VaultGroupCredentialsEntity.CurrentEpoch"/> only; credential key
/// material is never read through this query port.
/// </summary>
public sealed class SqlGroupEpochQueryService : IGroupEpochQueryService
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlGroupEpochQueryService(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<uint?> GetCurrentEpochAsync(ChannelId channelId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var channelIdGuid = channelId.Value;
        var entity = await db.VaultGroupCredentials
            .AsNoTracking()
            .Where(c => c.ChannelId == channelIdGuid)
            .Select(c => new { c.CurrentEpoch })
            .FirstOrDefaultAsync(ct);

        return entity?.CurrentEpoch;
    }
}
