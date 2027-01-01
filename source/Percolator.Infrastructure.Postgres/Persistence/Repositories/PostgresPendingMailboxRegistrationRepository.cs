namespace Percolator.Infrastructure.Postgres.Persistence.Repositories;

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
using Percolator.Infrastructure.Postgres.Persistence.Entities;

public sealed class PostgresPendingMailboxRegistrationRepository : IPendingMailboxRegistrationRepository
{
    private readonly IDbContextFactory<PercolatorRelayDbContext> _contextFactory;

    public PostgresPendingMailboxRegistrationRepository(IDbContextFactory<PercolatorRelayDbContext> contextFactory)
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
        const int batchSize = 500;
        string relayIdStr = relayIdentityId.Value.ToString();
        int pendingStatus = (int)RegistrationModerationStatus.PendingApproval;

        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        int total = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // Bounded batches keep per-statement lock time small on a flooded table.
            // ctid subquery is the portable way to LIMIT a DELETE on Postgres.
            int deleted = await db.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM pending_mailbox_registrations
                WHERE ctid IN (
                    SELECT ctid FROM pending_mailbox_registrations
                    WHERE relay_id = {relayIdStr}
                      AND status = {pendingStatus}
                      AND requested_at_utc < {requestedBeforeUtc}
                    LIMIT {batchSize})
                """, ct).ConfigureAwait(false);

            total += deleted;
            if (deleted < batchSize)
            {
                return total;
            }
        }
    }

    public async Task SaveAsync(
        PendingMailboxRegistration registration,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(registration);
        string relayIdStr = registration.RelayIdentityId.Value.ToString();
        var identityBytes = registration.ApplicantIdentityId.ToByteArray();

        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        // Atomic upsert — no check-then-insert window (cross-instance 23505 race,
        // §3.3). ON CONFLICT preserves the original requested_at_utc; only the
        // moderation outcome moves. The DO UPDATE latch stops a stale Pending-shaped
        // save resurrecting an already-decided row.
        var applicantKey = registration.ApplicantIdentityKey.ToArray();

        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO pending_mailbox_registrations
                (relay_id, applicant_routing_token, applicant_identity_key, status, requested_at_utc, decided_at_utc)
            VALUES ({relayIdStr}, {identityBytes}, {applicantKey}, {(int)registration.Status},
                    {registration.RequestedAtUtc}, {registration.DecidedAtUtc})
            ON CONFLICT (relay_id, applicant_routing_token)
            DO UPDATE SET status = EXCLUDED.status, decided_at_utc = EXCLUDED.decided_at_utc
            WHERE pending_mailbox_registrations.status = {(int)RegistrationModerationStatus.PendingApproval}
            """).ConfigureAwait(false);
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
