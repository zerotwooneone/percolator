using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemorySenderKeyDistributionRepository : ISenderKeyDistributionRepository
{
    private readonly List<SenderKeyDistributionRecord> _records = [];

    public IReadOnlyList<SenderKeyDistributionRecord> AllRecords => _records;

    public Task<IReadOnlyCollection<SenderKeyDistributionRecord>> GetDistributedRecipientsAsync(
        ChannelId channelId,
        SenderKeyChainId chainId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<SenderKeyDistributionRecord> result = _records
            .Where(r => r.ChannelId == channelId && r.ChainId == chainId)
            .ToList();
        return Task.FromResult(result);
    }

    public Task MarkDistributedAsync(SenderKeyDistributionRecord record, CancellationToken cancellationToken = default)
    {
        _records.RemoveAll(r =>
            r.ChannelId == record.ChannelId &&
            r.RecipientIdentityId == record.RecipientIdentityId &&
            r.RecipientDeviceId == record.RecipientDeviceId);
        _records.Add(record);
        return Task.CompletedTask;
    }

    public Task ClearForChannelAsync(ChannelId channelId, CancellationToken cancellationToken = default)
    {
        _records.RemoveAll(r => r.ChannelId == channelId);
        return Task.CompletedTask;
    }
}
