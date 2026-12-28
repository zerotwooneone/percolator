using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Simulator.Features.Topology;

namespace Percolator.Simulator.Features.RelayedChat;

internal sealed class SimulatorNotifyingRelayPreKeyRepositoryDecorator : IRelayPreKeyRepository
{
    private readonly IRelayPreKeyRepository _inner;
    private readonly SimulatedNodeId _nodeId;
    private readonly ConcurrentDictionary<RelayDeviceAccountId, int> _availableOpkCounts = new();

    public SimulatorNotifyingRelayPreKeyRepositoryDecorator(
        IRelayPreKeyRepository inner,
        SimulatedNodeId nodeId)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _nodeId = nodeId;
    }

    public async Task<RelayHostedPreKeyBundle?> GetAsync(
        RelayDeviceAccountId account,
        CancellationToken cancellationToken = default)
    {
        var bundle = await _inner.GetAsync(account, cancellationToken);
        if (bundle != null)
        {
            _availableOpkCounts[account] = bundle.AvailableOneTimePreKeyCount;
        }
        return bundle;
    }

    public async Task<IReadOnlyList<RelayHostedPreKeyBundle>> GetAllForAccountAsync(
        PublicIdentityId ownerIdentityId,
        CancellationToken cancellationToken = default)
    {
        var bundles = await _inner.GetAllForAccountAsync(ownerIdentityId, cancellationToken);
        foreach (var bundle in bundles)
        {
            _availableOpkCounts[bundle.Account] = bundle.AvailableOneTimePreKeyCount;
        }
        return bundles;
    }

    public Task<bool> HasActivePreKeyAsync(
        RelayDeviceAccountId account,
        CancellationToken cancellationToken = default)
    {
        return _inner.HasActivePreKeyAsync(account, cancellationToken);
    }

    public async Task SaveAsync(
        RelayHostedPreKeyBundle bundle,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);

        await _inner.SaveAsync(bundle, cancellationToken);
        _availableOpkCounts[bundle.Account] = bundle.AvailableOneTimePreKeyCount;
    }

    public async Task DeleteAsync(
        RelayDeviceAccountId account,
        CancellationToken cancellationToken = default)
    {
        await _inner.DeleteAsync(account, cancellationToken);
        _availableOpkCounts.TryRemove(account, out _);
    }

    public async Task<PreKeyBundle?> ConsumePreKeyBundleAsync(
        RelayDeviceAccountId account,
        CancellationToken cancellationToken = default)
    {
        var bundle = await _inner.ConsumePreKeyBundleAsync(account, cancellationToken);
        if (bundle != null)
        {
            _availableOpkCounts.AddOrUpdate(account, 0, (_, current) => Math.Max(0, current - 1));
        }
        return bundle;
    }

    public Task<int> PruneExpiredAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
    {
        return _inner.PruneExpiredAsync(cutoffUtc, cancellationToken);
    }

    public Task<bool> IsIdentityKeyHostedAsync(
        IdentityKey identityKey,
        CancellationToken cancellationToken = default)
    {
        return _inner.IsIdentityKeyHostedAsync(identityKey, cancellationToken);
    }

    public int GetAvailableOpkCount(RelayDeviceAccountId account)
    {
        if (_availableOpkCounts.TryGetValue(account, out var count))
        {
            return count;
        }
        var bundle = _inner.GetAsync(account).GetAwaiter().GetResult();
        if (bundle != null)
        {
            _availableOpkCounts[account] = bundle.AvailableOneTimePreKeyCount;
            return bundle.AvailableOneTimePreKeyCount;
        }
        return 0;
    }

    public int GetTotalHostedOpkCount()
    {
        return _availableOpkCounts.Values.Sum();
    }
}
