using Percolator.Application.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryRatchetSessionRepository : IRatchetSessionRepository
{
    private readonly Dictionary<(PublicIdentityId, DeviceId, PublicIdentityId, DeviceId, PublicIdentityId), DirectRatchetSessionRecord> _records = [];

    public int DeleteCount { get; private set; }

    public Task<DirectRatchetSessionRecord?> GetRecordAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        _records.TryGetValue((ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId), out var record);
        return Task.FromResult(record);
    }

    public Task SaveRecordAsync(
        DirectRatchetSessionRecord record,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        _records[(record.OwnerIdentityId, record.OwnerDeviceId, record.RemotePeerId, record.RemoteDeviceId, relayIdentityId)] = record;
        return Task.CompletedTask;
    }

    public Task DeleteRecordAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        DeleteCount++;
        _records.Remove((ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId));
        return Task.CompletedTask;
    }

    public async Task<DirectRatchetSession?> GetActiveSessionAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        var record = await GetRecordAsync(ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId, ct).ConfigureAwait(false);
        return record?.ActiveSession;
    }
}
