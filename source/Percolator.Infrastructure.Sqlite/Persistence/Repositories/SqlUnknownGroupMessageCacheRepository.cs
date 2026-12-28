// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Apps.Chat.Ingress;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqlUnknownGroupMessageCacheRepository : IUnknownGroupMessageCacheRepository
{
    public const int MaxCacheCapacity = 500;
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlUnknownGroupMessageCacheRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task AddAsync(UnknownGroupMessageRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        // Enforce bounded capacity limit (max 500 cached envelopes)
        int currentCount = await db.ChatUnknownGroupMessages.CountAsync(ct);
        if (currentCount >= MaxCacheCapacity)
        {
            int toEvictCount = currentCount - MaxCacheCapacity + 1;
            var oldestToEvict = await db.ChatUnknownGroupMessages
                .OrderBy(m => (long)m.ReceivedAtUnixMs)
                .Take(toEvictCount)
                .ToListAsync(ct);

            if (oldestToEvict.Count > 0)
            {
                db.ChatUnknownGroupMessages.RemoveRange(oldestToEvict);
            }
        }

        var entity = new ChatUnknownGroupMessageEntity
        {
            Id = record.Id.Value,
            ChannelId = record.ChannelId.Value,
            AuthorId = record.AuthorId.ToByteArray(),
            EncryptedPayload = record.EncryptedPayload.ToArray(),
            ReceivedAtUnixMs = record.ReceivedAtUnixMs,
            ExpiresAtUnixMs = record.ExpiresAtUnixMs
        };

        db.ChatUnknownGroupMessages.Add(entity);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<UnknownGroupMessageRecord>> GetByChannelIdAsync(ChannelId channelId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var channelGuid = channelId.Value;
        var entities = await db.ChatUnknownGroupMessages
            .AsNoTracking()
            .Where(m => m.ChannelId == channelGuid)
            .OrderBy(m => (long)m.ReceivedAtUnixMs)
            .ToListAsync(ct);

        return entities.Select(ToDomainModel).ToList();
    }

    public async Task RemoveAsync(PayloadId id, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var guid = id.Value;
        var entity = await db.ChatUnknownGroupMessages
            .FirstOrDefaultAsync(m => m.Id == guid, ct);

        if (entity != null)
        {
            db.ChatUnknownGroupMessages.Remove(entity);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<int> PurgeExpiredAsync(ulong currentTimestampUnixMs, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var expired = await db.ChatUnknownGroupMessages
            .Where(m => (long)m.ExpiresAtUnixMs <= (long)currentTimestampUnixMs)
            .ToListAsync(ct);

        if (expired.Count == 0)
        {
            return 0;
        }

        db.ChatUnknownGroupMessages.RemoveRange(expired);
        await db.SaveChangesAsync(ct);
        return expired.Count;
    }

    private static UnknownGroupMessageRecord ToDomainModel(ChatUnknownGroupMessageEntity entity)
    {
        return new UnknownGroupMessageRecord(
            PayloadId.FromGuid(entity.Id),
            ChannelId.FromGuid(entity.ChannelId),
            Domain.Identities.PublicIdentityId.FromBytes(entity.AuthorId),
            entity.EncryptedPayload,
            entity.ReceivedAtUnixMs,
            entity.ExpiresAtUnixMs);
    }
}
