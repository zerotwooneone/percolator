using System.Collections.Concurrent;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryPeerDeviceRegistrationStore : IPeerDeviceRegistrationStore
{
    private readonly ConcurrentDictionary<(PublicIdentityId, PublicIdentityId, PublicIdentityId, DeviceId), RegistrationId> _registrations = new();

    public int RecordCount { get; private set; }
    public int RemoveCount { get; private set; }

    public Task UpsertAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        PublicIdentityId relayIdentityId,
        DeviceId deviceId,
        RegistrationId registrationId,
        CancellationToken ct = default)
    {
        RecordCount++;
        _registrations[(localOwnerId, peerId, relayIdentityId, deviceId)] = registrationId;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<DeviceId, RegistrationId>> GetDeviceMapAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        IReadOnlyDictionary<DeviceId, RegistrationId> map = _registrations
            .Where(kv => kv.Key.Item1 == localOwnerId && kv.Key.Item2 == peerId && kv.Key.Item3 == relayIdentityId)
            .ToDictionary(kv => kv.Key.Item4, kv => kv.Value);
        return Task.FromResult(map);
    }

    public Task RemoveAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        PublicIdentityId relayIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        RemoveCount++;
        _registrations.TryRemove((localOwnerId, peerId, relayIdentityId, deviceId), out _);
        return Task.CompletedTask;
    }
}
