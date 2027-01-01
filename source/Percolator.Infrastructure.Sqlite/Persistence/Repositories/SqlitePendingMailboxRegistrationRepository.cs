namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqlitePendingMailboxRegistrationRepository : IPendingMailboxRegistrationRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _contextFactory;

    public SqlitePendingMailboxRegistrationRepository(IDbContextFactory<PercolatorDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<PendingMailboxRegistration?> GetByApplicantIdentityIdAsync(
        PublicIdentityId applicantIdentityId,
        CancellationToken ct = default)
    {
        var identityBytes = applicantIdentityId.ToByteArray();
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entity = await db.PendingMailboxRegistrations
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.ApplicantRoutingToken == identityBytes, ct)
            .ConfigureAwait(false);

        return entity != null ? MapEntityToDomain(entity) : null;
    }

    public async Task<IReadOnlyList<PendingMailboxRegistration>> GetPendingByRelayIdAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        string relayIdStr = relayIdentityId.Value.ToString();
        int pendingStatus = (int)RegistrationModerationStatus.PendingApproval;

        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entities = await db.PendingMailboxRegistrations
            .AsNoTracking()
            .Where(p => p.RelayId == relayIdStr && p.Status == pendingStatus)
            .OrderBy(p => p.RequestedAtUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return entities.Select(MapEntityToDomain).ToList();
    }

    public async Task<int> CountPendingByRelayIdAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        string relayIdStr = relayIdentityId.Value.ToString();
        int pendingStatus = (int)RegistrationModerationStatus.PendingApproval;

        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.PendingMailboxRegistrations
            .CountAsync(p => p.RelayId == relayIdStr && p.Status == pendingStatus, ct)
            .ConfigureAwait(false);
    }

    public async Task<int> PruneStalePendingRegistrationsAsync(
        PublicIdentityId relayIdentityId,
        DateTimeOffset requestedBeforeUtc,
        CancellationToken ct = default)
    {
        string relayIdStr = relayIdentityId.Value.ToString();
        int pendingStatus = (int)RegistrationModerationStatus.PendingApproval;

        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // Single-writer embedded store — a bounded row set per sweep is already
        // enforced by the caller's TTL window; no batching needed here.
        return await db.PendingMailboxRegistrations
            .Where(p => p.RelayId == relayIdStr && p.Status == pendingStatus
                && p.RequestedAtUtc < requestedBeforeUtc)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task SaveAsync(
        PendingMailboxRegistration registration,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(registration);
        string relayIdStr = registration.RelayIdentityId.Value.ToString();
        var identityBytes = registration.ApplicantIdentityId.ToByteArray();

        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PendingMailboxRegistrations
            .FirstOrDefaultAsync(p => p.RelayId == relayIdStr && p.ApplicantRoutingToken == identityBytes, ct)
            .ConfigureAwait(false);

        if (existing == null)
        {
            var entity = new PendingMailboxRegistrationEntity
            {
                RelayId = relayIdStr,
                ApplicantRoutingToken = identityBytes,
                ApplicantIdentityKey = registration.ApplicantIdentityKey.ToArray(),
                Status = (int)registration.Status,
                RequestedAtUtc = registration.RequestedAtUtc,
                DecidedAtUtc = registration.DecidedAtUtc
            };
            await db.PendingMailboxRegistrations.AddAsync(entity, ct).ConfigureAwait(false);
        }
        else
        {
            // Decided latch — a stale Pending-shaped save must not resurrect a
            // decided row (parity with the Postgres upsert's DO UPDATE WHERE guard).
            if (existing.Status != (int)RegistrationModerationStatus.PendingApproval)
            {
                return;
            }
            existing.Status = (int)registration.Status;
            existing.DecidedAtUtc = registration.DecidedAtUtc;
        }

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            await using var retryDb = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var reloaded = await retryDb.PendingMailboxRegistrations
                .FirstOrDefaultAsync(p => p.RelayId == relayIdStr && p.ApplicantRoutingToken == identityBytes, ct)
                .ConfigureAwait(false);
            if (reloaded != null)
            {
                if (reloaded.Status != (int)RegistrationModerationStatus.PendingApproval)
                {
                    return;
                }
                reloaded.Status = (int)registration.Status;
                reloaded.DecidedAtUtc = registration.DecidedAtUtc;
                await retryDb.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }
    }

    public async Task UpdateStatusAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId applicantIdentityId,
        RegistrationModerationStatus status,
        CancellationToken ct = default)
    {
        string relayIdStr = relayIdentityId.Value.ToString();
        var identityBytes = applicantIdentityId.ToByteArray();

        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // Decided latch — moderation outcomes are one-way; a racing second decision
        // is a guarded no-op instead of a silent last-writer-wins overwrite (§3.3).
        await db.PendingMailboxRegistrations
            .Where(p => p.RelayId == relayIdStr && p.ApplicantRoutingToken == identityBytes
                && p.Status == (int)RegistrationModerationStatus.PendingApproval)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Status, (int)status)
                .SetProperty(p => p.DecidedAtUtc, DateTimeOffset.UtcNow), ct)
            .ConfigureAwait(false);
    }

    public async Task DeleteByApplicantAsync(
        PublicIdentityId applicantIdentityId,
        CancellationToken ct = default)
    {
        var identityBytes = applicantIdentityId.ToByteArray();

        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.PendingMailboxRegistrations
            .Where(p => p.ApplicantRoutingToken == identityBytes)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);
    }

    private static PendingMailboxRegistration MapEntityToDomain(PendingMailboxRegistrationEntity entity)
    {
        Guid relayGuid = Guid.TryParse(entity.RelayId, out var g) ? g : Guid.Empty;
        var relayId = new PublicIdentityId(relayGuid);
        var applicantId = PublicIdentityId.FromBytes(entity.ApplicantRoutingToken);

        return new PendingMailboxRegistration(
            relayId,
            applicantId,
            IdentityKey.FromBytes(entity.ApplicantIdentityKey),
            (RegistrationModerationStatus)entity.Status,
            entity.RequestedAtUtc,
            entity.DecidedAtUtc);
    }
}
