namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

public sealed class SqliteSenderKeyDistributionRepository : ISenderKeyDistributionRepository
{
    private readonly PercolatorDbContext _dbContext;

    public SqliteSenderKeyDistributionRepository(PercolatorDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<IReadOnlyCollection<SenderKeyDistributionRecord>> GetDistributedRecipientsAsync(
        ChannelId channelId,
        SenderKeyChainId chainId,
        CancellationToken cancellationToken = default)
    {
        var channelGuid = channelId.Value;
        var chainValue = chainId.Value;

        var entities = await _dbContext.VaultSenderKeyDistributions
            .AsNoTracking()
            .Where(d => d.ChannelId == channelGuid && d.ChainId == chainValue)
            .ToListAsync(cancellationToken);

        return entities
            .Select(e => new SenderKeyDistributionRecord(
                new ChannelId(e.ChannelId),
                new PublicIdentityId(e.RecipientIdentityId),
                new DeviceId(e.RecipientDeviceId),
                new SenderKeyChainId(e.ChainId),
                e.DistributedAtUtc))
            .ToList();
    }

    public async Task MarkDistributedAsync(SenderKeyDistributionRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        var channelGuid = record.ChannelId.Value;
        var recipientGuid = record.RecipientIdentityId.Value;
        var deviceValue = record.RecipientDeviceId.Value;

        // Upsert: key rotation re-marks the same recipient device under a new chain ID,
        // so an existing row must be updated rather than inserted (prevents PK violations).
        var existing = await _dbContext.VaultSenderKeyDistributions
            .FirstOrDefaultAsync(
                d => d.ChannelId == channelGuid &&
                     d.RecipientIdentityId == recipientGuid &&
                     d.RecipientDeviceId == deviceValue,
                cancellationToken);

        if (existing == null)
        {
            await _dbContext.VaultSenderKeyDistributions.AddAsync(new VaultSenderKeyDistributionEntity
            {
                ChannelId = channelGuid,
                RecipientIdentityId = recipientGuid,
                RecipientDeviceId = deviceValue,
                ChainId = record.ChainId.Value,
                DistributedAtUtc = record.DistributedAtUtc
            }, cancellationToken);
        }
        else
        {
            existing.ChainId = record.ChainId.Value;
            existing.DistributedAtUtc = record.DistributedAtUtc;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task ClearForChannelAsync(ChannelId channelId, CancellationToken cancellationToken = default)
    {
        var channelGuid = channelId.Value;

        var entities = await _dbContext.VaultSenderKeyDistributions
            .Where(d => d.ChannelId == channelGuid)
            .ToListAsync(cancellationToken);

        if (entities.Count == 0)
        {
            return;
        }

        _dbContext.VaultSenderKeyDistributions.RemoveRange(entities);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
