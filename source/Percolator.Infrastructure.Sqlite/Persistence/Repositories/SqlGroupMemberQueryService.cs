namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Domain.Channels.ValueObjects;

/// <summary>
/// SQLite-backed CQRS read service projecting per-member group membership state.
/// Shares the canonical entity-to-domain member mapping with
/// <see cref="SqliteChannelRepository"/> so persistence semantics cannot drift
/// between the write and read sides.
/// </summary>
public sealed class SqlGroupMemberQueryService : IGroupMemberQueryService
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbFactory;

    public SqlGroupMemberQueryService(IDbContextFactory<PercolatorDbContext> dbFactory)
    {
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
    }

    public async Task<IReadOnlyList<GroupMemberReadModel>> GetGroupMembersAsync(
        ChannelId channelId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(channelId);

        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var memberEntities = await db.ChatChannelMembers
            .AsNoTracking()
            .Where(m => m.ChannelId == channelId.Value)
            .ToListAsync(ct).ConfigureAwait(false);

        return memberEntities
            .Select(SqliteChannelRepository.MapMemberToDomain)
            .Select(member => new GroupMemberReadModel(member.Id, member.Role, member.State))
            .ToList();
    }
}
