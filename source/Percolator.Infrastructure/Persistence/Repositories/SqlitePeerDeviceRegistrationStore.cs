namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

/// <summary>
/// SQLite-backed peer device registration store keyed by (local owner, peer ACI, relay identity, device id) → relay RegistrationId.
/// Registration ids are per-owner and per-relay, so every device-map operation is scoped by the relay identity value.
/// </summary>
public sealed class SqlitePeerDeviceRegistrationStore : IPeerDeviceRegistrationStore
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlitePeerDeviceRegistrationStore(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task UpsertAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        PublicIdentityId relayIdentityId,
        DeviceId deviceId,
        RegistrationId registrationId,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PeerDeviceRegistrations
            .FirstOrDefaultAsync(e => e.OwnerIdentityId == localOwnerId.Value && e.PeerIdentityId == peerId.Value && e.RelayIdentityId == relayIdentityId.Value && e.DeviceId == deviceId.Value, ct)
            .ConfigureAwait(false);

        if (existing == null)
        {
            db.PeerDeviceRegistrations.Add(new PeerDeviceRegistrationEntity
            {
                OwnerIdentityId = localOwnerId.Value,
                PeerIdentityId = peerId.Value,
                RelayIdentityId = relayIdentityId.Value,
                DeviceId = deviceId.Value,
                RegistrationId = registrationId.Value
            });
        }
        else
        {
            existing.RegistrationId = registrationId.Value;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<DeviceId, RegistrationId>> GetDeviceMapAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.PeerDeviceRegistrations
            .AsNoTracking()
            .Where(e => e.OwnerIdentityId == localOwnerId.Value && e.PeerIdentityId == peerId.Value && e.RelayIdentityId == relayIdentityId.Value)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var result = new Dictionary<DeviceId, RegistrationId>(rows.Count);
        foreach (var row in rows)
        {
            result[new DeviceId((byte)row.DeviceId)] = new RegistrationId(row.RegistrationId);
        }

        return result;
    }

    public async Task RemoveAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        PublicIdentityId relayIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PeerDeviceRegistrations
            .FirstOrDefaultAsync(e => e.OwnerIdentityId == localOwnerId.Value && e.PeerIdentityId == peerId.Value && e.RelayIdentityId == relayIdentityId.Value && e.DeviceId == deviceId.Value, ct)
            .ConfigureAwait(false);

        if (existing != null)
        {
            db.PeerDeviceRegistrations.Remove(existing);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }
}
