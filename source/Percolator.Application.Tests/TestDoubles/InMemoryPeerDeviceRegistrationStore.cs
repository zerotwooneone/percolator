using System.Collections.Concurrent;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryPeerDeviceRegistrationStore : IPeerDeviceRegistrationStore
{
    private readonly ConcurrentDictionary<(PublicIdentityId, RelayEndpoint, DeviceId), RegistrationId> _registrations = new();
    private readonly ConcurrentDictionary<PublicIdentityId, IdentityKey> _identityKeys = new();

    public int RecordCount { get; private set; }
    public int RemoveCount { get; private set; }

    public Task UpsertAsync(
        PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        DeviceId deviceId,
        RegistrationId registrationId,
        CancellationToken ct = default)
    {
        RecordCount++;
        _registrations[(peerId, relayEndpoint, deviceId)] = registrationId;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<DeviceId, RegistrationId>> GetDeviceMapAsync(
        PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct = default)
    {
        IReadOnlyDictionary<DeviceId, RegistrationId> map = _registrations
            .Where(kv => kv.Key.Item1 == peerId && kv.Key.Item2.Equals(relayEndpoint))
            .ToDictionary(kv => kv.Key.Item3, kv => kv.Value);
        return Task.FromResult(map);
    }

    public Task RemoveAsync(
        PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        RemoveCount++;
        _registrations.TryRemove((peerId, relayEndpoint, deviceId), out _);
        return Task.CompletedTask;
    }

    public Task UpsertIdentityKeyAsync(
        PublicIdentityId peerId,
        IdentityKey identityKey,
        CancellationToken ct = default)
    {
        _identityKeys[peerId] = identityKey;
        return Task.CompletedTask;
    }

    public Task<IdentityKey?> GetIdentityKeyAsync(
        PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        _identityKeys.TryGetValue(peerId, out var key);
        return Task.FromResult<IdentityKey?>(key);
    }
}
