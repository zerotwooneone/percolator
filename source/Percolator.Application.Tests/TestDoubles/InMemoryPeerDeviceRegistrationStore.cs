using System.Collections.Concurrent;
using Percolator.Application.Ports;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryPeerDeviceRegistrationStore : IPeerDeviceRegistrationStore
{
    private readonly ConcurrentDictionary<(PublicIdentityId, DeviceId), RegistrationId> _registrations = new();

    public int RecordCount { get; private set; }
    public int RemoveCount { get; private set; }

    public Task UpsertAsync(
        PublicIdentityId peerId,
        DeviceId deviceId,
        RegistrationId registrationId,
        CancellationToken ct = default)
    {
        RecordCount++;
        _registrations[(peerId, deviceId)] = registrationId;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<DeviceId, RegistrationId>> GetDeviceMapAsync(
        PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        IReadOnlyDictionary<DeviceId, RegistrationId> map = _registrations
            .Where(kv => kv.Key.Item1 == peerId)
            .ToDictionary(kv => kv.Key.Item2, kv => kv.Value);
        return Task.FromResult(map);
    }

    public Task RemoveAsync(
        PublicIdentityId peerId,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        RemoveCount++;
        _registrations.TryRemove((peerId, deviceId), out _);
        return Task.CompletedTask;
    }
}
