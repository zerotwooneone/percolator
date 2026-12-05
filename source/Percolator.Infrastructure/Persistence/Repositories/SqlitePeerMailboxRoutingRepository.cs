using Percolator.PluginSdk.Profiles;

// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqlitePeerMailboxRoutingRepository : IPeerMailboxRoutingRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlitePeerMailboxRoutingRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<PeerMailboxRoutingCapability?> GetByPeerIdAsync(Domain.Identities.PublicIdentityId peerId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var peerGuid = peerId.Value;

        var entity = await db.PeerMailboxRouting
            .AsNoTracking()
            .Where(r => r.PeerId == peerGuid)
            .OrderByDescending(r => r.LastSuccessAtUtc)
            .ThenByDescending(r => r.LastObservedAtUtc)
            .FirstOrDefaultAsync(ct);

        return entity != null ? MapEntityToDomain(entity) : null;
    }

    public async Task<IReadOnlyList<PeerMailboxRoutingCapability>> GetRoutesForPeerAsync(Domain.Identities.PublicIdentityId peerId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var peerGuid = peerId.Value;

        var entities = await db.PeerMailboxRouting
            .AsNoTracking()
            .Where(r => r.PeerId == peerGuid)
            .OrderByDescending(r => r.LastObservedAtUtc)
            .ToListAsync(ct);

        return entities.Select(MapEntityToDomain).ToList();
    }

    public async Task<PeerMailboxRoutingCapability?> GetBestRouteAsync(Domain.Identities.PublicIdentityId peerId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var peerGuid = peerId.Value;

        var entities = await db.PeerMailboxRouting
            .AsNoTracking()
            .Where(r => r.PeerId == peerGuid &&
                        (r.BackpressureCooldownUntilUtc == null || r.BackpressureCooldownUntilUtc <= nowUtc))
            .OrderByDescending(r => r.LastSuccessAtUtc)
            .ThenByDescending(r => r.LastObservedAtUtc)
            .ToListAsync(ct);

        var first = entities.FirstOrDefault();
        return first != null ? MapEntityToDomain(first) : null;
    }

    public async Task SaveAsync(PeerMailboxRoutingCapability capability, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(capability);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var peerGuid = capability.PeerId.Value;
        var endpointStr = capability.RelayEndpoint?.ToString() ?? string.Empty;
        var routingGuid = capability.RoutingToken.Value;
        var deliveryBytes = capability.DeliveryToken.Span.ToArray();
        var now = DateTimeOffset.UtcNow;

        var existing = await db.PeerMailboxRouting
            .FirstOrDefaultAsync(r => r.PeerId == peerGuid && r.RelayEndpoint == endpointStr, ct);

        if (existing == null)
        {
            var entity = new PeerMailboxRoutingEntity
            {
                PeerId = peerGuid,
                RelayEndpoint = endpointStr,
                RoutingToken = routingGuid,
                DeliveryToken = deliveryBytes,
                LastObservedAtUtc = capability.LastObservedAtUtc,
                LastSuccessAtUtc = capability.LastSuccessAtUtc,
                BackpressureCooldownUntilUtc = capability.BackpressureCooldownUntilUtc,
                UpdatedAtUtc = now
            };
            await db.PeerMailboxRouting.AddAsync(entity, ct);
        }
        else
        {
            existing.RoutingToken = routingGuid;
            existing.DeliveryToken = deliveryBytes;
            existing.LastObservedAtUtc = capability.LastObservedAtUtc;
            existing.LastSuccessAtUtc = capability.LastSuccessAtUtc;
            existing.BackpressureCooldownUntilUtc = capability.BackpressureCooldownUntilUtc;
            existing.UpdatedAtUtc = now;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 })
        {
            // Concurrent insert race condition: reload existing entity and update
            db.ChangeTracker.Clear();
            var reloaded = await db.PeerMailboxRouting
                .FirstOrDefaultAsync(r => r.PeerId == peerGuid && r.RelayEndpoint == endpointStr, ct);
            if (reloaded != null)
            {
                reloaded.RoutingToken = routingGuid;
                reloaded.DeliveryToken = deliveryBytes;
                reloaded.LastObservedAtUtc = capability.LastObservedAtUtc;
                reloaded.LastSuccessAtUtc = capability.LastSuccessAtUtc;
                reloaded.BackpressureCooldownUntilUtc = capability.BackpressureCooldownUntilUtc;
                reloaded.UpdatedAtUtc = now;
                await db.SaveChangesAsync(ct);
            }
        }
    }

    public async Task RecordBackpressureAsync(
        Domain.Identities.PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        TimeSpan retryAfter,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayEndpoint);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var peerGuid = peerId.Value;
        var endpointStr = relayEndpoint.ToString();

        var existing = await db.PeerMailboxRouting
            .FirstOrDefaultAsync(r => r.PeerId == peerGuid && r.RelayEndpoint == endpointStr, ct);

        if (existing != null)
        {
            existing.BackpressureCooldownUntilUtc = nowUtc.Add(retryAfter);
            existing.UpdatedAtUtc = nowUtc;
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task RecordSuccessAsync(
        Domain.Identities.PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayEndpoint);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var peerGuid = peerId.Value;
        var endpointStr = relayEndpoint.ToString();

        var existing = await db.PeerMailboxRouting
            .FirstOrDefaultAsync(r => r.PeerId == peerGuid && r.RelayEndpoint == endpointStr, ct);

        if (existing != null)
        {
            existing.LastSuccessAtUtc = nowUtc;
            existing.BackpressureCooldownUntilUtc = null;
            existing.UpdatedAtUtc = nowUtc;
            await db.SaveChangesAsync(ct);
        }
    }

    private static PeerMailboxRoutingCapability MapEntityToDomain(PeerMailboxRoutingEntity entity)
    {
        var peerId = new Domain.Identities.PublicIdentityId(entity.PeerId);
        var routingToken = new BlindedRoutingToken(entity.RoutingToken);
        var deliveryToken = DeliveryToken.FromSpan(entity.DeliveryToken);
        var relayEndpoint = RelayEndpoint.Parse(entity.RelayEndpoint);

        return new PeerMailboxRoutingCapability(
            peerId,
            routingToken,
            deliveryToken,
            relayEndpoint,
            entity.LastObservedAtUtc,
            entity.LastSuccessAtUtc,
            entity.BackpressureCooldownUntilUtc);
    }
}
