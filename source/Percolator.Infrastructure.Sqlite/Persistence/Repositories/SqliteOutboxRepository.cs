using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Infrastructure.Serialization;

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
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
public sealed class SqliteOutboxRepository : IOutboxRepository
{
    private static long _globalSequenceNumber = DateTimeOffset.UtcNow.Ticks;
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;
    private readonly Domain.Common.IDateTimeProvider _timeProvider;

    public SqliteOutboxRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory, Domain.Common.IDateTimeProvider timeProvider)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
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
    public async Task<bool> HasPendingPairwiseJobsForChannelAsync(Domain.Identities.PublicIdentityId ownerId, Domain.Channels.ValueObjects.ChannelId channelId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var channelGuid = channelId.Value;
        var now = _timeProvider.UtcNow;
        var pendingStatus = (int)OutboxStatus.Pending;
        var inFlightStatus = (int)OutboxStatus.InFlight;
        var pairwiseRouteType = (int)DeliveryRouteType.RelayedOneToOne;
        // A pairwise job (e.g. SKDM) only blocks a group fanout while delivery is still plausible:
        // never-failed jobs (fresh Pending, or first-attempt InFlight incl. expired-lease orphans awaiting reclaim),
        // or a retry attempt actively running under a live lease. A job already sitting in retry backoff
        // is degraded — the fanout proceeds and the receiver-side pending-ingress spool/replay recovers late keys.
        return await db.OpsOutboxJobs
            .AsNoTracking()
            .AnyAsync(j => j.OwnerIdentityId == ownerGuid
                        && j.ChannelId == channelGuid
                        && j.DeliveryRouteType == pairwiseRouteType
                        && ((j.Status == inFlightStatus && j.NextAttemptAtUtc > now)
                            || (j.RetryCount == 0 && (j.Status == pendingStatus || j.Status == inFlightStatus))), ct)
            .ConfigureAwait(false);
    }

    public async Task SaveAsync(OutboxJob job, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.OpsOutboxJobs
            .FirstOrDefaultAsync(j => j.Id == job.Id, ct);
        // When delivered, scrub both plaintext payload and cached per-device ciphertexts from SQLite storage
        var payloadBytes = job.Status == OutboxStatus.Delivered
            ? Array.Empty<byte>()
            : job.Payload.ToArray();
        var cachedBlob = job.Status == OutboxStatus.Delivered
            ? Array.Empty<byte>()
            : OutboxCachedPayloadsStorageSerializer.Serialize(job.CachedDevicePayloads);
        var ownerGuid = job.OwnerIdentityId.Value;
        var recipientGuid = job.RecipientIdentityId.HasValue ? job.RecipientIdentityId.Value.Value : (Guid?)null;
        var targetEndpoint = job.Route.RelayEndpoint?.ToString() ?? string.Empty;
        var targetRelayIdentityId = (Guid?)job.Route.RelayIdentityId.Value;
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
                SenderDeviceId = job.SenderDeviceId.Value,
                ChannelId = job.ChannelId.Value,
                RecipientId = recipientGuid,
                RecipientDeviceId = job.RecipientDeviceId?.Value,
                PayloadKind = (int)job.PayloadKind,
                DeliveryRouteType = (int)job.Route.Type,
                TargetRelayEndpoint = targetEndpoint,
                TargetRelayIdentityId = targetRelayIdentityId,
                TargetRoutingToken = targetRouting,
                TargetDeliveryToken = targetDelivery,
                Payload = payloadBytes,
                CachedDeviceEnvelopesBlob = cachedBlob,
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
            existing.SenderDeviceId = job.SenderDeviceId.Value;
            existing.ChannelId = job.ChannelId.Value;
            existing.RecipientId = recipientGuid;
            existing.RecipientDeviceId = job.RecipientDeviceId?.Value;
            existing.PayloadKind = (int)job.PayloadKind;
            existing.DeliveryRouteType = (int)job.Route.Type;
            existing.TargetRelayEndpoint = targetEndpoint;
            existing.TargetRelayIdentityId = targetRelayIdentityId;
            existing.TargetRoutingToken = targetRouting;
            existing.TargetDeliveryToken = targetDelivery;
            existing.Payload = payloadBytes;
            existing.CachedDeviceEnvelopesBlob = cachedBlob;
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
                new Domain.Identities.PublicIdentityId(entity.TargetRelayIdentityId ?? Guid.Empty),
                entity.TargetDeliveryToken != null ? DeliveryToken.FromBytes(entity.TargetDeliveryToken) : null),
            DeliveryRouteType.RelayedGroup => new DeliveryRoute(
                DeliveryRouteType.RelayedGroup,
                null,
                RelayEndpoint.Parse(entity.TargetRelayEndpoint),
                new Domain.Identities.PublicIdentityId(entity.TargetRelayIdentityId ?? Guid.Empty),
                null),
            _ => throw new InvalidOperationException($"Unsupported persistent delivery route type: {entity.DeliveryRouteType}")
        };
        var senderDeviceId = new DeviceId(entity.SenderDeviceId);
        DeviceId? recipientDeviceId = entity.RecipientDeviceId.HasValue && entity.RecipientDeviceId.Value != 0u
            ? new DeviceId(entity.RecipientDeviceId.Value)
            : null;
        var cachedPayloads = OutboxCachedPayloadsStorageSerializer.Deserialize(entity.CachedDeviceEnvelopesBlob);

        return OutboxJob.Rehydrate(
            entity.Id,
            channelId,
            ownerId,
            senderDeviceId,
            recipientId,
            recipientDeviceId,
            route,
            entity.Payload,
            (OutboxStatus)entity.Status,
            entity.RetryCount,
            entity.MaxAttempts,
            entity.CreatedAtUtc,
            entity.NextAttemptAtUtc,
            (OutboxPayloadKind)entity.PayloadKind,
            cachedPayloads);
    }
}
