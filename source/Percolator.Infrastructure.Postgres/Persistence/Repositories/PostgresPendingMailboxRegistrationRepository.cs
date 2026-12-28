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
        // moderation outcome moves.
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO pending_mailbox_registrations
                (relay_id, applicant_routing_token, status, requested_at_utc, decided_at_utc)
            VALUES ({relayIdStr}, {identityBytes}, {(int)registration.Status},
                    {registration.RequestedAtUtc}, {registration.DecidedAtUtc})
            ON CONFLICT (relay_id, applicant_routing_token)
            DO UPDATE SET status = EXCLUDED.status, decided_at_utc = EXCLUDED.decided_at_utc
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
        var existing = await db.PendingMailboxRegistrations
            .FirstOrDefaultAsync(p => p.RelayId == relayIdStr && p.ApplicantRoutingToken == identityBytes, ct)
            .ConfigureAwait(false);

        if (existing != null)
        {
            existing.Status = (int)status;
            existing.DecidedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    private static PendingMailboxRegistration MapEntityToDomain(PendingMailboxRegistrationEntity entity)
    {
        Guid relayGuid = Guid.TryParse(entity.RelayId, out var g) ? g : Guid.Empty;
        var relayId = new PublicIdentityId(relayGuid);
        var applicantId = PublicIdentityId.FromBytes(entity.ApplicantRoutingToken);

        return new PendingMailboxRegistration(
            relayId,
            applicantId,
            (RegistrationModerationStatus)entity.Status,
            entity.RequestedAtUtc,
            entity.DecidedAtUtc);
    }
}
