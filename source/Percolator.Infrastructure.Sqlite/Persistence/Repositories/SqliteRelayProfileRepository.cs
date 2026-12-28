// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqliteRelayProfileRepository : IRelayProfileRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqliteRelayProfileRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    private async ValueTask<TResult> WithContextAsync<TResult>(CancellationToken ct, Func<PercolatorDbContext, ValueTask<TResult>> action)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await action(db).ConfigureAwait(false);
    }

    public ValueTask<RelayHostedProfileSlot?> GetSlotAsync(BlindedProfileLocator locator, CancellationToken ct = default)
    {
        var locatorBytes = locator.Span.ToArray();

        return WithContextAsync(ct, async dbContext =>
        {
            var entity = await dbContext.RelayProfileSlots
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.BlindedLocator == locatorBytes, ct);

            if (entity == null)
            {
                return null;
            }

            var package = new ProfileCiphertextPackage(entity.Nonce, entity.Ciphertext);
            return new RelayHostedProfileSlot(
                locator,
                entity.WriteTokenHash,
                package,
                entity.Revision,
                entity.ExpiresAtUtc);
        });
    }

    public ValueTask<DomainResult> SaveSlotAsync(RelayHostedProfileSlot slot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(slot);

        var locatorBytes = slot.Id.Span.ToArray();

        return WithContextAsync(ct, async dbContext =>
        {
            var existing = await dbContext.RelayProfileSlots
                .FirstOrDefaultAsync(s => s.BlindedLocator == locatorBytes, ct);

            if (existing == null)
            {
                var entity = new RelayProfileSlotEntity
                {
                    BlindedLocator = locatorBytes,
                    WriteTokenHash = (byte[])slot.WriteTokenHash.Clone(),
                    Ciphertext = (byte[])slot.Package.Ciphertext.Clone(),
                    Nonce = (byte[])slot.Package.Nonce.Clone(),
                    Revision = slot.Revision,
                    ExpiresAtUtc = slot.ExpiresAtUtc
                };
                await dbContext.RelayProfileSlots.AddAsync(entity, ct);
            }
            else
            {
                if (!CryptographicOperations.FixedTimeEquals(existing.WriteTokenHash, slot.WriteTokenHash))
                {
                    return DomainResult.Failure(new DomainError("UNAUTHORIZED_PROFILE_WRITE", "Invalid write token for profile slot."));
                }

                if (slot.Revision <= existing.Revision)
                {
                    return DomainResult.Failure(new DomainError("STALE_PROFILE_REVISION", "New profile revision must be strictly greater than current revision."));
                }

                existing.Ciphertext = (byte[])slot.Package.Ciphertext.Clone();
                existing.Nonce = (byte[])slot.Package.Nonce.Clone();
                existing.Revision = slot.Revision;
                existing.ExpiresAtUtc = slot.ExpiresAtUtc;
            }

            await dbContext.SaveChangesAsync(ct);
            return DomainResult.Success();
        });
    }

    public ValueTask<DomainResult> DeleteSlotAsync(BlindedProfileLocator locator, ProfileWriteToken writeToken, CancellationToken ct = default)
    {
        var locatorBytes = locator.Span.ToArray();

        return WithContextAsync(ct, async dbContext =>
        {
            var existing = await dbContext.RelayProfileSlots
                .FirstOrDefaultAsync(s => s.BlindedLocator == locatorBytes, ct);

            if (existing == null)
            {
                return DomainResult.Success();
            }

            var expectedHash = SHA256.HashData(writeToken.Span);
            if (!CryptographicOperations.FixedTimeEquals(existing.WriteTokenHash, expectedHash))
            {
                return DomainResult.Failure(new DomainError("UNAUTHORIZED_PROFILE_DELETE", "Invalid write token for profile slot deletion."));
            }

            dbContext.RelayProfileSlots.Remove(existing);
            await dbContext.SaveChangesAsync(ct);
            return DomainResult.Success();
        });
    }

    public async ValueTask<int> PruneExpiredAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
    {
        int totalPurged = 0;
        while (!ct.IsCancellationRequested)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var stale = await db.RelayProfileSlots
                .Where(s => s.ExpiresAtUtc <= cutoffUtc)
                .OrderBy(s => s.ExpiresAtUtc)
                .Select(s => s.BlindedLocator)
                .Take(500)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            if (stale.Count == 0)
            {
                break;
            }

            var stubs = stale.Select(locator => new RelayProfileSlotEntity { BlindedLocator = locator });
            db.RelayProfileSlots.RemoveRange(stubs);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            totalPurged += stale.Count;

            if (stale.Count < 500)
            {
                break;
            }
        }

        return totalPurged;
    }
}
