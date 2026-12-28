namespace Percolator.Infrastructure.Postgres.Persistence.Repositories;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Postgres.Persistence.Entities;

public sealed class PostgresRelayAciIdentityKeyPinRepository : IRelayAciIdentityKeyPinRepository
{
    private readonly IDbContextFactory<PercolatorRelayDbContext> _contextFactory;

    public PostgresRelayAciIdentityKeyPinRepository(IDbContextFactory<PercolatorRelayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async ValueTask<IdentityKey?> GetPinnedKeyAsync(PublicIdentityId aci, CancellationToken ct = default)
    {
        var aciBytes = aci.ToByteArray();
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var pin = await db.RelayAciIdentityKeyPins
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Aci == aciBytes, ct)
            .ConfigureAwait(false);

        return pin is null ? null : IdentityKey.FromSpan(pin.IdentityKey);
    }

    public async ValueTask<bool> TryPinAsync(
        PublicIdentityId aci,
        IdentityKey identityKey,
        DateTimeOffset pinnedAtUtc,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identityKey);
        var aciBytes = aci.ToByteArray();

        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        // INSERT ... ON CONFLICT DO NOTHING — the unique aci primary key arbitrates the
        // first-sight race atomically: exactly one concurrent issuer wins (1 = this
        // call pinned, 0 = a pin already existed). No exception-path ambiguity: a lost
        // race and a storage failure are distinct outcomes (§3.3 of postgres-sql.md).
        var inserted = await db.Database.ExecuteSqlAsync(
            $"INSERT INTO relay_aci_identity_key_pins (aci, identity_key, pinned_at_utc) VALUES ({aciBytes}, {identityKey.Span.ToArray()}, {pinnedAtUtc}) ON CONFLICT (aci) DO NOTHING",
            ct).ConfigureAwait(false);

        return inserted == 1;
    }
}
