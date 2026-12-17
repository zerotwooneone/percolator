using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence;

namespace Percolator.Simulator.Features.RelayedChat;

internal sealed class SimulatorRelayQueryService : ISimulatorRelayQueryService
{
    private readonly IDbContextFactory<PercolatorDbContext>? _contextFactory;
    private readonly PercolatorDbContext? _dbContext;

    [ActivatorUtilitiesConstructor]
    public SimulatorRelayQueryService(PercolatorDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public SimulatorRelayQueryService(IDbContextFactory<PercolatorDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    private async Task<TResult> WithContextAsync<TResult>(Func<PercolatorDbContext, Task<TResult>> action)
    {
        if (_contextFactory != null)
        {
            await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
            return await action(context).ConfigureAwait(false);
        }

        return await action(_dbContext!).ConfigureAwait(false);
    }

    public async Task<int> GetHostedOpkCountAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        var opks = await GetHostedOneTimePreKeysAsync(ownerIdentityId, deviceId, ct);
        return opks.Count;
    }

    public Task<bool> HasActivePreKeyAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        var ownerBytes = ownerIdentityId.ToByteArray();
        return WithContextAsync(async dbContext =>
        {
            return await dbContext.RelayPreKeys
                .AsNoTracking()
                .AnyAsync(k => k.OwnerIdentityId == ownerBytes && k.DeviceId == deviceId.Value, ct);
        });
    }

    public Task<IReadOnlyList<SimulatorHostedPreKeyReadModel>> GetHostedOneTimePreKeysAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        var ownerBytes = ownerIdentityId.ToByteArray();
        return WithContextAsync<IReadOnlyList<SimulatorHostedPreKeyReadModel>>(async dbContext =>
        {
            var opks = await dbContext.RelayOneTimePreKeys
                .AsNoTracking()
                .Where(k => k.OwnerIdentityId == ownerBytes && k.DeviceId == deviceId.Value)
                .OrderBy(k => k.PreKeyId)
                .ToListAsync(ct);

            return opks.Select(d => new SimulatorHostedPreKeyReadModel(d.PreKeyId, d.PublicKey)).ToList();
        });
    }

    public Task<IReadOnlyList<HostedPreKeySummaryReadModel>> GetHostedPreKeySummariesAsync(
        CancellationToken ct = default)
    {
        return WithContextAsync<IReadOnlyList<HostedPreKeySummaryReadModel>>(async dbContext =>
        {
            var prekeys = await dbContext.RelayPreKeys.AsNoTracking().ToListAsync(ct);
            var opks = await dbContext.RelayOneTimePreKeys.AsNoTracking().ToListAsync(ct);

            var groupedOpks = opks
                .GroupBy(o => (Convert.ToHexString(o.OwnerIdentityId), (int)o.DeviceId))
                .ToDictionary(g => g.Key, g => g.Count());

            var result = new List<HostedPreKeySummaryReadModel>();
            foreach (var pk in prekeys)
            {
                var hex = Convert.ToHexString(pk.OwnerIdentityId);
                var devId = (int)pk.DeviceId;
                groupedOpks.TryGetValue((hex, devId), out var count);
                result.Add(new HostedPreKeySummaryReadModel(
                    hex,
                    devId,
                    HasSignedPreKey: true,
                    count));
            }

            foreach (var ((hex, devId), count) in groupedOpks)
            {
                if (result.All(r => r.RoutingTokenHex != hex || r.DeviceId != devId))
                {
                    result.Add(new HostedPreKeySummaryReadModel(
                        hex,
                        devId,
                        HasSignedPreKey: false,
                        count));
                }
            }

            return result;
        });
    }

    public Task<IReadOnlyList<ExchangeMailboxQueueReadModel>> GetMailboxQueuesAsync(
        CancellationToken ct = default)
    {
        return WithContextAsync<IReadOnlyList<ExchangeMailboxQueueReadModel>>(async dbContext =>
        {
            var capabilities = await dbContext.RelayMailboxCapabilities.AsNoTracking().ToListAsync(ct);
            var envelopes = await dbContext.RelayQueuedEnvelopes.AsNoTracking().ToListAsync(ct);
            var grouped = envelopes
                .GroupBy(e => (Convert.ToHexString(e.OwnerIdentityId), e.DeviceId))
                .ToDictionary(g => g.Key, g => (Count: g.Count(), Bytes: g.Sum(x => (long)x.EnvelopePayload.Length)));

            var list = new List<ExchangeMailboxQueueReadModel>();
            foreach (var cap in capabilities)
            {
                var hex = Convert.ToHexString(cap.OwnerIdentityId);
                grouped.TryGetValue((hex, cap.DeviceId), out var stats);
                list.Add(new ExchangeMailboxQueueReadModel(
                    $"{hex}:{cap.DeviceId}",
                    stats.Count,
                    stats.Bytes,
                    $"[EncryptedPackage: {stats.Count} envelopes, {stats.Bytes} bytes]"));
            }

            return list;
        });
    }

    public Task<IReadOnlyList<HostedGroupLedgerReadModel>> GetHostedGroupLedgersAsync(
        CancellationToken ct = default)
    {
        return WithContextAsync<IReadOnlyList<HostedGroupLedgerReadModel>>(async dbContext =>
        {
            var epochs = await dbContext.RelayLedgerEpochs.AsNoTracking().ToListAsync(ct);
            return epochs.Select(l => new HostedGroupLedgerReadModel(
                l.ChannelId.ToString("N"),
                l.CurrentEpoch,
                0,
                0)).ToList();
        });
    }
}
