using Microsoft.EntityFrameworkCore;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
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

    public async Task<PeerIdentityKeyPinRecord?> GetPinRecordAsync(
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

        return existing is null ? null : ToRecord(existing);
    }

    public async Task<IdentityPinOutcome> VerifyOrPinAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey observedKey,
        DateTimeOffset observedAtUtc,
        IdentityTrustDirection direction = IdentityTrustDirection.Sending,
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
                PinnedAtUtc = observedAtUtc,
                VerificationStatus = (int)IdentityVerificationStatus.Default,
                NeedsApproval = false
            }, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return IdentityPinOutcome.PinnedFirstUse;
        }

        var matches = existing.IdentityPublicKey.AsSpan().SequenceEqual(observedKey.Span);

        if (direction == IdentityTrustDirection.Receiving)
        {
            if (matches)
            {
                return IdentityPinOutcome.MatchedExisting;
            }

            // Inbound observation: accept the rotation so a reinstalled peer does not
            // brick messaging, but flag it unverified + needing approval for outbound.
            existing.IdentityPublicKey = observedKey.Span.ToArray();
            existing.PinnedAtUtc = observedAtUtc;
            existing.VerificationStatus = (int)IdentityVerificationStatus.Unverified;
            existing.NeedsApproval = true;
            existing.VerifiedAtUtc = null;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return IdentityPinOutcome.KeyRotatedNeedsApproval;
        }

        // Sending: halt when the key differs or a pending approval/rotation is unresolved.
        if (matches && !existing.NeedsApproval
            && existing.VerificationStatus != (int)IdentityVerificationStatus.Unverified)
        {
            return IdentityPinOutcome.MatchedExisting;
        }

        return IdentityPinOutcome.KeyMismatch;
    }

    public async Task<DomainResult> AcknowledgeKeyChangeAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey expectedKey,
        DateTimeOffset timestampUtc,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PeerIdentityKeyPins
            .FirstOrDefaultAsync(
                p => p.OwnerIdentityId == localOwnerId.Value && p.PeerIdentityId == peerId.Value,
                ct)
            .ConfigureAwait(false);

        if (existing is null || !existing.IdentityPublicKey.AsSpan().SequenceEqual(expectedKey.Span))
        {
            return DomainResult.Failure(new DomainError("KEY_MISMATCH", "Stored pin does not match the expected key."));
        }

        existing.VerificationStatus = (int)IdentityVerificationStatus.Default;
        existing.NeedsApproval = false;
        existing.PinnedAtUtc = timestampUtc;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async Task<DomainResult> SetVerificationStatusAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey expectedKey,
        IdentityVerificationStatus status,
        DateTimeOffset timestampUtc,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PeerIdentityKeyPins
            .FirstOrDefaultAsync(
                p => p.OwnerIdentityId == localOwnerId.Value && p.PeerIdentityId == peerId.Value,
                ct)
            .ConfigureAwait(false);

        if (existing is null || !existing.IdentityPublicKey.AsSpan().SequenceEqual(expectedKey.Span))
        {
            return DomainResult.Failure(new DomainError("KEY_MISMATCH", "Stored pin does not match the expected key."));
        }

        existing.VerificationStatus = (int)status;
        if (status == IdentityVerificationStatus.Verified)
        {
            existing.NeedsApproval = false;
            existing.VerifiedAtUtc = timestampUtc;
        }
        else if (status == IdentityVerificationStatus.Unverified)
        {
            existing.VerifiedAtUtc = null;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    private static PeerIdentityKeyPinRecord ToRecord(PeerIdentityKeyPinEntity entity) => new(
        new PublicIdentityId(entity.OwnerIdentityId),
        new PublicIdentityId(entity.PeerIdentityId),
        IdentityKey.FromSpan(entity.IdentityPublicKey),
        entity.PinnedAtUtc,
        (IdentityVerificationStatus)entity.VerificationStatus,
        entity.NeedsApproval,
        entity.VerifiedAtUtc);
}
