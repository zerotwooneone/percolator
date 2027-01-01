namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

/// <summary>
/// SQLite-backed CQRS read service projecting the group's GV2 profile surface
/// (title, timer, avatar, description, roster). Shares the canonical
/// entity-to-domain member and group-profile mappings with
/// <see cref="SqliteChannelRepository"/> so read/write semantics cannot drift.
/// </summary>
public sealed class SqlGroupProfileQueryService : IGroupProfileQueryService
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbFactory;

    public SqlGroupProfileQueryService(IDbContextFactory<PercolatorDbContext> dbFactory)
    {
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
    }

    public async Task<GroupProfileReadModel?> GetGroupProfileAsync(
        ChannelId channelId,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var entity = await db.ChatChannels
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == channelId.Value && c.Type == ChatChannelTypes.Group, ct)
            .ConfigureAwait(false);
        if (entity == null)
        {
            return null;
        }

        var memberEntities = await db.ChatChannelMembers
            .AsNoTracking()
            .Where(m => m.ChannelId == channelId.Value)
            .ToListAsync(ct).ConfigureAwait(false);

        var members = memberEntities
            .Select(SqliteChannelRepository.MapMemberToDomain)
            .Select(member => new GroupMemberReadModel(member.Id, member.Role, member.State))
            .ToList();

        var (avatar, description) = SqliteChannelRepository.MapGroupProfileToDomain(entity);

        return new GroupProfileReadModel(
            channelId,
            entity.Name,
            entity.DisappearingMessageTimerSeconds,
            avatar,
            description,
            members,
            // Tolerate non-canonical stored endpoints: Parse would throw and fault the
            // whole profile read — degrade the dial hint to null instead.
            !string.IsNullOrWhiteSpace(entity.RelayEndpoint)
            && RelayEndpoint.Create(entity.RelayEndpoint) is { IsSuccess: true } relayEndpoint
                ? relayEndpoint.Value
                : null);
    }
}
