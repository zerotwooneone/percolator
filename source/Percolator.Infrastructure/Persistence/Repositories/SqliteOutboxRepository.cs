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
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
public sealed class SqliteOutboxRepository : IOutboxRepository
{
    private static long _globalSequenceNumber = DateTimeOffset.UtcNow.Ticks;
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;
    private readonly Domain.Common.IDateTimeProvider _timeProvider;

    public SqliteOutboxRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory, Domain.Common.IDateTimeProvider? timeProvider = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _timeProvider = timeProvider ?? new Common.SystemDateTimeProvider();
    }
    public async Task<OutboxJob?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entity = await db.OpsOutboxJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == id, ct);
        return entity != null ? MapEntityToDomain(entity) : null;
    }
    public async Task<IReadOnlyList<OutboxJob>> GetPendingJobsForOwnerAsync(Domain.Identities.PublicIdentityId ownerId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var entities = await db.OpsOutboxJobs
            .AsNoTracking()
            .Where(j => j.OwnerIdentityId == ownerGuid && (OutboxStatus)j.Status == OutboxStatus.Pending)
            .OrderBy(j => j.NextAttemptAtUtc)
            .ThenBy(j => j.SequenceNumber)
            .ToListAsync(ct);
        return entities.Select(MapEntityToDomain).ToList();
    }
    public async Task<IReadOnlyList<OutboxJob>> GetDuePendingJobsAsync(DateTimeOffset asOfUtc, int limit = 50, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var pendingStatus = (int)OutboxStatus.Pending;
        var entities = await db.OpsOutboxJobs
            .AsNoTracking()
            .Where(j => j.Status == pendingStatus && j.NextAttemptAtUtc != null && j.NextAttemptAtUtc <= asOfUtc)
            .OrderBy(j => j.NextAttemptAtUtc)
            .ThenBy(j => j.SequenceNumber)
            .Take(limit)
            .ToListAsync(ct);
        return entities.Select(MapEntityToDomain).ToList();
    }
    public async Task<IReadOnlyList<OutboxJob>> ClaimDuePendingJobsAsync(int batchSize, string workerInstanceId, TimeSpan leaseDuration, CancellationToken ct = default)
    {
        if (batchSize <= 0) return Array.Empty<OutboxJob>();
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var now = _timeProvider.UtcNow;
        var pendingStatus = (int)OutboxStatus.Pending;
        var inFlightStatus = (int)OutboxStatus.InFlight;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var entities = await db.OpsOutboxJobs
            .Where(j => (j.Status == pendingStatus && j.NextAttemptAtUtc != null && j.NextAttemptAtUtc <= now)
                     || (j.Status == inFlightStatus && j.NextAttemptAtUtc != null && j.NextAttemptAtUtc <= now))
            .OrderBy(j => j.NextAttemptAtUtc)
            .ThenBy(j => j.SequenceNumber)
            .Take(batchSize)
            .ToListAsync(ct);

        if (entities.Count == 0)
        {
            await tx.RollbackAsync(ct);
            return Array.Empty<OutboxJob>();
        }

        var leaseExpiry = now.Add(leaseDuration);
        foreach (var entity in entities)
        {
            entity.Status = inFlightStatus;
            entity.NextAttemptAtUtc = leaseExpiry;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return entities.Select(MapEntityToDomain).ToList();
    }
    public async Task SaveAsync(OutboxJob job, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.OpsOutboxJobs
            .FirstOrDefaultAsync(j => j.Id == job.Id, ct);
        // When delivered, scrub the plaintext payload from SQLite storage
        var payloadBytes = job.Status == OutboxStatus.Delivered
            ? Array.Empty<byte>()
            : job.Payload.ToArray();
        var ownerGuid = job.OwnerIdentityId.Value;
        var recipientGuid = job.RecipientIdentityId.HasValue ? job.RecipientIdentityId.Value.Value : (Guid?)null;
        var targetEndpoint = job.Route.RelayEndpoint?.ToString() ?? string.Empty;
        var targetRouting = job.Route.TargetIdentityId.HasValue
            ? job.Route.TargetIdentityId.Value.ToByteArray()
            : Array.Empty<byte>();
        var targetDelivery = job.Route.TargetDeliveryToken?.Span.ToArray();

        bool isNew = existing == null;
        if (isNew)
        {
            var entity = new OpsOutboxJobEntity
            {
                Id = job.Id,
                SequenceNumber = Interlocked.Increment(ref _globalSequenceNumber),
                OwnerIdentityId = ownerGuid,
                ChannelId = job.ChannelId.Value,
                RecipientId = recipientGuid,
                DeliveryRouteType = (int)job.Route.Type,
                TargetRelayEndpoint = targetEndpoint,
                TargetRoutingToken = targetRouting,
                TargetDeliveryToken = targetDelivery,
                Payload = payloadBytes,
                Status = (int)job.Status,
                RetryCount = job.RetryCount,
                MaxAttempts = job.MaxAttempts,
                NextAttemptAtUtc = job.NextAttemptAtUtc,
                CreatedAtUtc = job.CreatedAtUtc
            };
            await db.OpsOutboxJobs.AddAsync(entity, ct);
        }
        else if (existing != null)
        {
            existing.OwnerIdentityId = ownerGuid;
            existing.ChannelId = job.ChannelId.Value;
            existing.RecipientId = recipientGuid;
            existing.DeliveryRouteType = (int)job.Route.Type;
            existing.TargetRelayEndpoint = targetEndpoint;
            existing.TargetRoutingToken = targetRouting;
            existing.TargetDeliveryToken = targetDelivery;
            existing.Payload = payloadBytes;
            existing.Status = (int)job.Status;
            existing.RetryCount = job.RetryCount;
            existing.NextAttemptAtUtc = job.NextAttemptAtUtc;
        }
        await db.SaveChangesAsync(ct);
    }
    private static OutboxJob MapEntityToDomain(OpsOutboxJobEntity entity)
    {
        var channelId = new ChannelId(entity.ChannelId);
        var ownerId = new Domain.Identities.PublicIdentityId(entity.OwnerIdentityId);
        Domain.Identities.PublicIdentityId? recipientId = entity.RecipientId.HasValue
            ? new Domain.Identities.PublicIdentityId(entity.RecipientId.Value)
            : null;
        var route = (DeliveryRouteType)entity.DeliveryRouteType switch
        {
            DeliveryRouteType.RelayedOneToOne => new DeliveryRoute(
                DeliveryRouteType.RelayedOneToOne,
                recipientId,
                RelayEndpoint.Parse(entity.TargetRelayEndpoint),
                entity.TargetDeliveryToken != null ? DeliveryToken.FromBytes(entity.TargetDeliveryToken) : null),
            DeliveryRouteType.RelayedGroup => new DeliveryRoute(
                DeliveryRouteType.RelayedGroup,
                null,
                RelayEndpoint.Parse(entity.TargetRelayEndpoint),
                null),
            _ => throw new InvalidOperationException($"Unsupported persistent delivery route type: {entity.DeliveryRouteType}")
        };
        return OutboxJob.Rehydrate(
            entity.Id,
            channelId,
            ownerId,
            Percolator.Domain.Identities.ValueObjects.DeviceId.Primary,
            recipientId,
            recipientId.HasValue ? Percolator.Domain.Identities.ValueObjects.DeviceId.Primary : null,
            route,
            entity.Payload,
            (OutboxStatus)entity.Status,
            entity.RetryCount,
            entity.MaxAttempts,
            entity.CreatedAtUtc,
            entity.NextAttemptAtUtc);
    }
}
