namespace Percolator.Infrastructure.Persistence.Repositories;

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// Thread-safe peer device registration store keyed by (peer ACI, device id) → relay RegistrationId.
/// </summary>
public sealed class SqlitePeerDeviceRegistrationStore : IPeerDeviceRegistrationStore
{
    private readonly ConcurrentDictionary<PublicIdentityId, ConcurrentDictionary<DeviceId, RegistrationId>> _devicesByPeer = new();

    public Task UpsertAsync(
        PublicIdentityId peerId,
        DeviceId deviceId,
        RegistrationId registrationId,
        CancellationToken ct = default)
    {
        var map = _devicesByPeer.GetOrAdd(peerId, _ => new ConcurrentDictionary<DeviceId, RegistrationId>());
        map[deviceId] = registrationId;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<DeviceId, RegistrationId>> GetDeviceMapAsync(
        PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        if (_devicesByPeer.TryGetValue(peerId, out var map))
        {
            IReadOnlyDictionary<DeviceId, RegistrationId> copy = new Dictionary<DeviceId, RegistrationId>(map);
            return Task.FromResult(copy);
        }

        IReadOnlyDictionary<DeviceId, RegistrationId> empty = new Dictionary<DeviceId, RegistrationId>();
        return Task.FromResult(empty);
    }

    public Task RemoveAsync(
        PublicIdentityId peerId,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        if (_devicesByPeer.TryGetValue(peerId, out var map))
        {
            map.TryRemove(deviceId, out _);
        }

        return Task.CompletedTask;
    }
}
