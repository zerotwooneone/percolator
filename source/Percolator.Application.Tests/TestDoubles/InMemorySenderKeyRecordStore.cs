using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemorySenderKeyRecordStore : ISenderKeyRecordStore
{
    private readonly Dictionary<(ChannelId, PublicIdentityId, DeviceId), SenderKeyRecordBytes> _records = [];

    public Task<SenderKeyRecordBytes?> LoadAsync(
        ChannelId distributionId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default)
    {
        _records.TryGetValue((distributionId, senderId, senderDeviceId), out var record);
        return Task.FromResult(record);
    }

    public Task StoreAsync(
        ChannelId distributionId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        SenderKeyRecordBytes record,
        CancellationToken ct = default)
    {
        _records[(distributionId, senderId, senderDeviceId)] = record;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(
        ChannelId distributionId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default)
    {
        _records.Remove((distributionId, senderId, senderDeviceId));
        return Task.CompletedTask;
    }
}
