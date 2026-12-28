namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqliteRelayAciIdentityKeyPinRepository : IRelayAciIdentityKeyPinRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _contextFactory;

    public SqliteRelayAciIdentityKeyPinRepository(IDbContextFactory<PercolatorDbContext> contextFactory)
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
        await db.RelayAciIdentityKeyPins.AddAsync(new RelayAciIdentityKeyPinEntity
        {
            Aci = aciBytes,
            IdentityKey = identityKey.Span.ToArray(),
            PinnedAtUtc = pinnedAtUtc
        }, ct).ConfigureAwait(false);

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException)
        {
            // Unique constraint on the Aci key: verify a pin now exists before reporting
            // a lost first-sight race — rethrow when the failure was something else.
            await using var verify = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var exists = await verify.RelayAciIdentityKeyPins
                .AsNoTracking()
                .AnyAsync(p => p.Aci == aciBytes, ct)
                .ConfigureAwait(false);
            if (!exists)
            {
                throw;
            }

            return false;
        }
    }
}
