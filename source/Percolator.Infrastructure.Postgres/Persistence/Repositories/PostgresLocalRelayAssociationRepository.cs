namespace Percolator.Infrastructure.Postgres.Persistence.Repositories;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Infrastructure.Postgres.Persistence.Entities;

public sealed class PostgresLocalRelayAssociationRepository : ILocalRelayAssociationRepository
{
    private readonly IDbContextFactory<PercolatorRelayDbContext> _contextFactory;

    public PostgresLocalRelayAssociationRepository(IDbContextFactory<PercolatorRelayDbContext> contextFactory)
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

        // ON CONFLICT DO NOTHING — idempotent authorize; a concurrent duplicate grant is
        // a no-op rather than a 23505, matching the SQLite check-then-insert intent
        // under Postgres MVCC concurrency.
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO local_relay_associations (relay_id, authorized_routing_token, created_at_utc) VALUES ({relayId}, {identityBytes}, {DateTimeOffset.UtcNow}) ON CONFLICT (relay_id, authorized_routing_token) DO NOTHING",
            ct).ConfigureAwait(false);
    }
}
