// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Domain.Channels.ValueObjects;

public sealed class SqlGroupInvitationQueryService : IGroupInvitationQueryService
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlGroupInvitationQueryService(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<IReadOnlyList<GroupInvitationSummaryReadModel>> GetPendingInvitationsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entities = await db.ChatGroupInvitations
            .AsNoTracking()
            .Where(i => i.Status == (int)GroupInvitationStatus.Pending)
            .ToListAsync(ct);

        return entities
            .OrderBy(i => i.ExpiresAtUnixMs)
            .Select(e => new GroupInvitationSummaryReadModel(
                new InvitationId(e.Id),
                ChannelId.FromGuid(e.TargetGroupChannelId),
                e.GroupName,
                Domain.Identities.PublicIdentityId.FromBytes(e.InviterId),
                e.ExpiresAtUnixMs,
                (GroupInvitationStatus)e.Status)).ToList();
    }
}
