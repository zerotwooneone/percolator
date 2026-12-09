using Percolator.Application.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryRatchetSessionRepository : IRatchetSessionRepository
{
    private readonly Dictionary<(PublicIdentityId, DeviceId, PublicIdentityId, DeviceId), DirectRatchetSession> _sessions = [];

    public int DeleteCount { get; private set; }

    public Task<DirectRatchetSession?> GetSessionAsync(
        PublicIdentityId ownerId,
        DeviceId senderDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        CancellationToken ct = default)
    {
        _sessions.TryGetValue((ownerId, senderDeviceId, remotePeerId, remoteDeviceId), out var session);
        return Task.FromResult(session);
    }

    public Task SaveSessionAsync(DirectRatchetSession session, CancellationToken ct = default)
    {
        _sessions[(session.OwnerIdentityId, session.OwnerDeviceId, session.RemotePeerId, session.RemoteDeviceId)] = session;
        return Task.CompletedTask;
    }

    public Task DeleteSessionAsync(
        PublicIdentityId ownerId,
        DeviceId senderDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        CancellationToken ct = default)
    {
        DeleteCount++;
        _sessions.Remove((ownerId, senderDeviceId, remotePeerId, remoteDeviceId));
        return Task.CompletedTask;
    }
}
