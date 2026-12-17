using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;

// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;
using System;
using System.Buffers.Binary;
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
            : SerializeCachedDevicePayloads(job.CachedDevicePayloads);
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
                SenderDeviceId = job.SenderDeviceId.Value,
                ChannelId = job.ChannelId.Value,
                RecipientId = recipientGuid,
                RecipientDeviceId = job.RecipientDeviceId?.Value,
                PayloadKind = (int)job.PayloadKind,
                DeliveryRouteType = (int)job.Route.Type,
                TargetRelayEndpoint = targetEndpoint,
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
                entity.TargetDeliveryToken != null ? DeliveryToken.FromBytes(entity.TargetDeliveryToken) : null),
            DeliveryRouteType.RelayedGroup => new DeliveryRoute(
                DeliveryRouteType.RelayedGroup,
                null,
                RelayEndpoint.Parse(entity.TargetRelayEndpoint),
                null),
            _ => throw new InvalidOperationException($"Unsupported persistent delivery route type: {entity.DeliveryRouteType}")
        };
        var senderDeviceId = entity.SenderDeviceId == 0u ? DeviceId.Primary : new DeviceId(entity.SenderDeviceId);
        DeviceId? recipientDeviceId = entity.RecipientDeviceId.HasValue && entity.RecipientDeviceId.Value != 0u
            ? new DeviceId(entity.RecipientDeviceId.Value)
            : null;
        var cachedPayloads = DeserializeCachedDevicePayloads(entity.CachedDeviceEnvelopesBlob);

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

    private static byte[]? SerializeCachedDevicePayloads(
        IReadOnlyDictionary<DeviceId, (RegistrationId RegistrationId, ReadOnlyMemory<byte> WireBytes)> cached)
    {
        if (cached.Count == 0) return null;

        int totalLen = 4;
        foreach (var (_, (_, wire)) in cached)
        {
            totalLen += 12 + wire.Length;
        }

        var buffer = new byte[totalLen];
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(0, 4), cached.Count);
        int offset = 4;
        foreach (var (deviceId, (regId, wire)) in cached)
        {
            BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset, 4), deviceId.Value);
            BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset + 4, 4), regId.Value);
            BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset + 8, 4), wire.Length);
            wire.Span.CopyTo(buffer.AsSpan(offset + 12, wire.Length));
            offset += 12 + wire.Length;
        }

        return buffer;
    }

    private static Dictionary<DeviceId, (RegistrationId RegistrationId, ReadOnlyMemory<byte> WireBytes)>? DeserializeCachedDevicePayloads(byte[]? blob)
    {
        if (blob == null || blob.Length < 4) return null;

        int count = BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(0, 4));
        if (count <= 0) return null;

        var result = new Dictionary<DeviceId, (RegistrationId, ReadOnlyMemory<byte>)>(count);
        int offset = 4;
        for (int i = 0; i < count && offset + 12 <= blob.Length; i++)
        {
            uint devId = BinaryPrimitives.ReadUInt32BigEndian(blob.AsSpan(offset, 4));
            uint regId = BinaryPrimitives.ReadUInt32BigEndian(blob.AsSpan(offset + 4, 4));
            int len = BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(offset + 8, 4));
            offset += 12;
            if (len < 0 || offset + len > blob.Length) break;
            var wire = blob.AsSpan(offset, len).ToArray();
            offset += len;
            result[new DeviceId(devId)] = (regId is >= 1 and <= 16383 ? new RegistrationId(regId) : default, wire);
        }

        return result;
    }
}
