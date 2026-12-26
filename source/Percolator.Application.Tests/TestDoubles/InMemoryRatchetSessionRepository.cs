using Percolator.Application.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

/// <summary>
/// In-memory double that mirrors <c>SqliteRatchetSessionRepository</c> semantics: records
/// are detached on read via a snapshot round-trip, so test code cannot mutate stored state
/// without an explicit <see cref="SaveRecordAsync"/> — the same way a real serialize would
/// isolate the stored row.
/// </summary>
public sealed class InMemoryRatchetSessionRepository : IRatchetSessionRepository
{
    private readonly Dictionary<(PublicIdentityId, DeviceId, PublicIdentityId, DeviceId, PublicIdentityId), DirectRatchetSessionRecord> _records = [];

    public Task<DirectRatchetSessionRecord?> GetRecordAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        _records.TryGetValue((ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId), out var record);
        return Task.FromResult(record == null ? null : RoundTrip(record));
    }

    public Task SaveRecordAsync(
        DirectRatchetSessionRecord record,
        CancellationToken ct = default)
    {
        _records[(record.OwnerIdentityId, record.OwnerDeviceId, record.RemotePeerId, record.RemoteDeviceId, record.RelayIdentityId)] = RoundTrip(record);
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
        _records.Remove((ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId));
        return Task.CompletedTask;
    }

    public async Task<bool> HasActiveSessionAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        var record = await GetRecordAsync(ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId, ct).ConfigureAwait(false);
        return record?.ActiveSession != null;
    }

    private static DirectRatchetSessionRecord RoundTrip(DirectRatchetSessionRecord record)
    {
        var active = record.ActiveSession?.ExportSnapshot();
        var archived = record.ArchivedSessions.Select(s => s.ExportSnapshot()).ToList();

        var copy = DirectRatchetSessionRecord.Rehydrate(
            record.OwnerIdentityId,
            record.OwnerDeviceId,
            record.RemotePeerId,
            record.RemoteDeviceId,
            record.RelayIdentityId,
            active != null ? DirectRatchetSession.Rehydrate(record.OwnerIdentityId, record.OwnerDeviceId, record.RemotePeerId, record.RemoteDeviceId, active) : null,
            archived.Select(s => DirectRatchetSession.Rehydrate(record.OwnerIdentityId, record.OwnerDeviceId, record.RemotePeerId, record.RemoteDeviceId, s)).ToList(),
            record.LastAct,
            record.DirectionChangeCount);

        return copy;
    }
}
