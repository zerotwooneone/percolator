namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

/// <summary>
/// SQLite-backed peer device registration store keyed by (peer ACI, relay endpoint, device id) → relay RegistrationId.
/// Registration ids are per-relay, so every device-map operation is scoped by the normalized relay endpoint value.
/// </summary>
public sealed class SqlitePeerDeviceRegistrationStore : IPeerDeviceRegistrationStore
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlitePeerDeviceRegistrationStore(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task UpsertAsync(
        PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        DeviceId deviceId,
        RegistrationId registrationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayEndpoint);
        var endpointValue = relayEndpoint.Value;
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PeerDeviceRegistrations
            .FirstOrDefaultAsync(e => e.PeerIdentityId == peerId.Value && e.RelayEndpoint == endpointValue && e.DeviceId == deviceId.Value, ct)
            .ConfigureAwait(false);

        if (existing == null)
        {
            db.PeerDeviceRegistrations.Add(new PeerDeviceRegistrationEntity
            {
                PeerIdentityId = peerId.Value,
                RelayEndpoint = endpointValue,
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
        PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayEndpoint);
        var endpointValue = relayEndpoint.Value;
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.PeerDeviceRegistrations
            .AsNoTracking()
            .Where(e => e.PeerIdentityId == peerId.Value && e.RelayEndpoint == endpointValue)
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
        PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        DeviceId deviceId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayEndpoint);
        var endpointValue = relayEndpoint.Value;
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PeerDeviceRegistrations
            .FirstOrDefaultAsync(e => e.PeerIdentityId == peerId.Value && e.RelayEndpoint == endpointValue && e.DeviceId == deviceId.Value, ct)
            .ConfigureAwait(false);

        if (existing != null)
        {
            db.PeerDeviceRegistrations.Remove(existing);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task UpsertIdentityKeyAsync(
        PublicIdentityId peerId,
        IdentityKey identityKey,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identityKey);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PeerIdentityKeys
            .FirstOrDefaultAsync(e => e.PeerIdentityId == peerId.Value, ct)
            .ConfigureAwait(false);

        if (existing == null)
        {
            db.PeerIdentityKeys.Add(new PeerIdentityKeyEntity
            {
                PeerIdentityId = peerId.Value,
                IdentityKey = identityKey.Span.ToArray()
            });
        }
        else
        {
            existing.IdentityKey = identityKey.Span.ToArray();
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IdentityKey?> GetIdentityKeyAsync(
        PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.PeerIdentityKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.PeerIdentityId == peerId.Value, ct)
            .ConfigureAwait(false);

        return existing == null || existing.IdentityKey.Length != 32
            ? null
            : IdentityKey.FromSpan(existing.IdentityKey);
    }
}
