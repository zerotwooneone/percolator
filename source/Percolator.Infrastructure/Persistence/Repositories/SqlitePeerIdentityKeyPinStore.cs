using Microsoft.EntityFrameworkCore;
using Percolator.Application.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

namespace Percolator.Infrastructure.Persistence.Repositories;

public sealed class SqlitePeerIdentityKeyPinStore : IPeerIdentityKeyPinStore
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlitePeerIdentityKeyPinStore(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<IdentityKey?> GetPinnedKeyAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PeerIdentityKeyPins
            .AsNoTracking()
            .FirstOrDefaultAsync(
                p => p.OwnerIdentityId == localOwnerId.Value && p.PeerIdentityId == peerId.Value,
                ct)
            .ConfigureAwait(false);

        return existing is null ? null : IdentityKey.FromSpan(existing.IdentityPublicKey);
    }

    public async Task<IdentityPinOutcome> VerifyOrPinAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey observedKey,
        DateTimeOffset observedAtUtc,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PeerIdentityKeyPins
            .FirstOrDefaultAsync(
                p => p.OwnerIdentityId == localOwnerId.Value && p.PeerIdentityId == peerId.Value,
                ct)
            .ConfigureAwait(false);

        if (existing is null)
        {
            await db.PeerIdentityKeyPins.AddAsync(new PeerIdentityKeyPinEntity
            {
                OwnerIdentityId = localOwnerId.Value,
                PeerIdentityId = peerId.Value,
                IdentityPublicKey = observedKey.Span.ToArray(),
                PinnedAtUtc = observedAtUtc
            }, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return IdentityPinOutcome.PinnedFirstUse;
        }

        return existing.IdentityPublicKey.AsSpan().SequenceEqual(observedKey.Span)
            ? IdentityPinOutcome.MatchedExisting
            : IdentityPinOutcome.KeyMismatch;
    }
}
