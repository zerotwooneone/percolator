using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;

// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Channels.ValueObjects;

public sealed class SqlOutboxQueryService : IOutboxQueryService
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlOutboxQueryService(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<IReadOnlyList<OutboxJobSummaryReadModel>> GetPendingJobsAsync(int limit = 50, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var pendingStatus = (int)OutboxStatus.Pending;
        var summaries = await db.OpsOutboxJobs
            .AsNoTracking()
            .Where(j => j.Status == pendingStatus)
            .OrderBy(j => j.NextAttemptAtUtc)
            .Take(limit)
            .Select(j => new
            {
                j.Id,
                j.ChannelId,
                j.OwnerIdentityId,
                j.RecipientId,
                j.DeliveryRouteType,
                j.Status,
                j.RetryCount,
                j.MaxAttempts,
                j.CreatedAtUtc,
                j.NextAttemptAtUtc
            })
            .ToListAsync(ct);

        return summaries.Select(s => new OutboxJobSummaryReadModel(
            s.Id,
            new ChannelId(s.ChannelId),
            new Domain.Identities.PublicIdentityId(s.OwnerIdentityId),
            s.RecipientId.HasValue ? new Domain.Identities.PublicIdentityId(s.RecipientId.Value) : null,
            (DeliveryRouteType)s.DeliveryRouteType,
            (OutboxStatus)s.Status,
            s.RetryCount,
            s.MaxAttempts,
            s.CreatedAtUtc,
            s.NextAttemptAtUtc)).ToList();
    }

    public async Task<IReadOnlyList<OutboxJobSummaryReadModel>> GetFailedJobsAsync(int limit = 50, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var failedStatus = (int)OutboxStatus.Failed;
        var summaries = await db.OpsOutboxJobs
            .AsNoTracking()
            .Where(j => j.Status == failedStatus)
            .OrderByDescending(j => j.CreatedAtUtc)
            .Take(limit)
            .Select(j => new
            {
                j.Id,
                j.ChannelId,
                j.OwnerIdentityId,
                j.RecipientId,
                j.DeliveryRouteType,
                j.Status,
                j.RetryCount,
                j.MaxAttempts,
                j.CreatedAtUtc,
                j.NextAttemptAtUtc
            })
            .ToListAsync(ct);

        return summaries.Select(s => new OutboxJobSummaryReadModel(
            s.Id,
            new ChannelId(s.ChannelId),
            new Domain.Identities.PublicIdentityId(s.OwnerIdentityId),
            s.RecipientId.HasValue ? new Domain.Identities.PublicIdentityId(s.RecipientId.Value) : null,
            (DeliveryRouteType)s.DeliveryRouteType,
            (OutboxStatus)s.Status,
            s.RetryCount,
            s.MaxAttempts,
            s.CreatedAtUtc,
            s.NextAttemptAtUtc)).ToList();
    }

    public async Task<OutboxJobSummaryReadModel?> GetJobSummaryByIdAsync(Guid jobId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var summary = await db.OpsOutboxJobs
            .AsNoTracking()
            .Where(j => j.Id == jobId)
            .Select(j => new
            {
                j.Id,
                j.ChannelId,
                j.OwnerIdentityId,
                j.RecipientId,
                j.DeliveryRouteType,
                j.Status,
                j.RetryCount,
                j.MaxAttempts,
                j.CreatedAtUtc,
                j.NextAttemptAtUtc
            })
            .FirstOrDefaultAsync(ct);

        if (summary == null)
        {
            return null;
        }

        return new OutboxJobSummaryReadModel(
            summary.Id,
            new ChannelId(summary.ChannelId),
            new Domain.Identities.PublicIdentityId(summary.OwnerIdentityId),
            summary.RecipientId.HasValue ? new Domain.Identities.PublicIdentityId(summary.RecipientId.Value) : null,
            (DeliveryRouteType)summary.DeliveryRouteType,
            (OutboxStatus)summary.Status,
            summary.RetryCount,
            summary.MaxAttempts,
            summary.CreatedAtUtc,
            summary.NextAttemptAtUtc);
    }

    public async Task<IReadOnlyList<OutboxJobSummaryReadModel>> GetJobsForOwnerAsync(Domain.Identities.PublicIdentityId ownerId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var summaries = await db.OpsOutboxJobs
            .AsNoTracking()
            .Where(j => j.OwnerIdentityId == ownerGuid)
            .OrderByDescending(j => j.CreatedAtUtc)
            .Select(j => new
            {
                j.Id,
                j.ChannelId,
                j.OwnerIdentityId,
                j.RecipientId,
                j.DeliveryRouteType,
                j.Status,
                j.RetryCount,
                j.MaxAttempts,
                j.CreatedAtUtc,
                j.NextAttemptAtUtc
            })
            .ToListAsync(ct);

        return summaries.Select(s => new OutboxJobSummaryReadModel(
            s.Id,
            new ChannelId(s.ChannelId),
            new Domain.Identities.PublicIdentityId(s.OwnerIdentityId),
            s.RecipientId.HasValue ? new Domain.Identities.PublicIdentityId(s.RecipientId.Value) : null,
            (DeliveryRouteType)s.DeliveryRouteType,
            (OutboxStatus)s.Status,
            s.RetryCount,
            s.MaxAttempts,
            s.CreatedAtUtc,
            s.NextAttemptAtUtc)).ToList();
    }
}
