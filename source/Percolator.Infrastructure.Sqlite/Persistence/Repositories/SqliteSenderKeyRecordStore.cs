namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// SQLite-backed store for opaque serialized native libsignal <c>SenderKeyRecord</c> blobs.
/// The contents are cryptographically opaque to Percolator — the infrastructure never parses
/// or mutates them; it only loads and stores them on behalf of the native GroupCipher.
/// </summary>
public sealed class SqliteSenderKeyRecordStore : ISenderKeyRecordStore
{
    private readonly IDbContextFactory<PercolatorDbContext> _contextFactory;

    public SqliteSenderKeyRecordStore(IDbContextFactory<PercolatorDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<SenderKeyRecordBytes?> LoadAsync(
        ChannelId distributionId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default)
    {
        var channelGuid = distributionId.Value;
        var senderGuid = senderId.Value;
        var device = senderDeviceId.Value;

        await using var dbContext = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entity = await dbContext.VaultSenderKeyRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(
                r => r.ChannelId == channelGuid && r.SenderIdentityId == senderGuid && r.SenderDeviceId == device,
                ct)
            .ConfigureAwait(false);

        return entity == null ? null : SenderKeyRecordBytes.FromSpan(entity.RecordBytes);
    }

    public async Task StoreAsync(
        ChannelId distributionId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        SenderKeyRecordBytes record,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        var channelGuid = distributionId.Value;
        var senderGuid = senderId.Value;
        var device = senderDeviceId.Value;
        var bytes = record.Span.ToArray();

        await using var dbContext = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await dbContext.VaultSenderKeyRecords
            .FirstOrDefaultAsync(
                r => r.ChannelId == channelGuid && r.SenderIdentityId == senderGuid && r.SenderDeviceId == device,
                ct)
            .ConfigureAwait(false);

        if (existing == null)
        {
            await dbContext.VaultSenderKeyRecords.AddAsync(new VaultSenderKeyRecordEntity
            {
                ChannelId = channelGuid,
                SenderIdentityId = senderGuid,
                SenderDeviceId = device,
                RecordBytes = bytes,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
        }
        else
        {
            existing.RecordBytes = bytes;
            existing.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(
        ChannelId distributionId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default)
    {
        var channelGuid = distributionId.Value;
        var senderGuid = senderId.Value;
        var device = senderDeviceId.Value;

        await using var dbContext = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await dbContext.VaultSenderKeyRecords
            .FirstOrDefaultAsync(
                r => r.ChannelId == channelGuid && r.SenderIdentityId == senderGuid && r.SenderDeviceId == device,
                ct)
            .ConfigureAwait(false);

        if (existing != null)
        {
            dbContext.VaultSenderKeyRecords.Remove(existing);
            await dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }
}
