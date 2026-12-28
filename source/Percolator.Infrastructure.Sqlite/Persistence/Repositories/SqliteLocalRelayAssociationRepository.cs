namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqliteLocalRelayAssociationRepository : ILocalRelayAssociationRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _contextFactory;

    public SqliteLocalRelayAssociationRepository(IDbContextFactory<PercolatorDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<bool> IsAuthorizedAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default)
    {
        var identityBytes = applicantIdentityId.ToByteArray();
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.LocalRelayAssociations
            .AsNoTracking()
            .AnyAsync(a => a.AuthorizedRoutingToken == identityBytes, ct)
            .ConfigureAwait(false);
    }

    public async Task AuthorizeAsync(PublicIdentityId relayIdentityId, PublicIdentityId applicantIdentityId, CancellationToken ct = default)
    {
        string relayId = relayIdentityId.Value.ToString();
        var identityBytes = applicantIdentityId.ToByteArray();
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.LocalRelayAssociations
            .FirstOrDefaultAsync(a => a.RelayId == relayId && a.AuthorizedRoutingToken == identityBytes, ct)
            .ConfigureAwait(false);

        if (existing == null)
        {
            var entity = new LocalRelayAssociationEntity
            {
                RelayId = relayId,
                AuthorizedRoutingToken = identityBytes,
                CreatedAtUtc = DateTimeOffset.UtcNow
            };
            await db.LocalRelayAssociations.AddAsync(entity, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }
}
