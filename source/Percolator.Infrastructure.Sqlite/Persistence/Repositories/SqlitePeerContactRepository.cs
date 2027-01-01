// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqlitePeerContactRepository : IPeerContactRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlitePeerContactRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<PeerContact?> GetByPeerIdAsync(Domain.Identities.PublicIdentityId ownerId, Domain.Identities.PublicIdentityId remotePeerId, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var remoteGuid = remotePeerId.Value;

        var entity = await db.PeerContacts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.OwnerIdentityId == ownerGuid && c.RemotePeerId == remoteGuid, cancellationToken);

        if (entity == null)
        {
            return null;
        }

        var devices = await db.PeerContactDevices
            .AsNoTracking()
            .Where(d => d.OwnerIdentityId == ownerGuid && d.RemotePeerId == remoteGuid)
            .Select(d => new DeviceId(d.DeviceId))
            .ToListAsync(cancellationToken);

        var pubKey = entity.PrimaryPublicKey != null && entity.PrimaryPublicKey.Length == 32
            ? IdentityKey.FromSpan(entity.PrimaryPublicKey)
            : null;

        var nickname = ContactNickname.Create(entity.Nickname, remotePeerId);

        return PeerContact.Rehydrate(
            ownerId,
            remotePeerId,
            nickname,
            (PeerTrustLevel)entity.TrustLevel,
            (ContactState)entity.State,
            entity.CreatedAtUtc,
            entity.LastSeenAtUtc,
            pubKey,
            devices);
    }

    public async Task<IReadOnlyList<PeerContact>> GetAllForOwnerAsync(Domain.Identities.PublicIdentityId ownerId, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;

        var entities = await db.PeerContacts
            .AsNoTracking()
            .Where(c => c.OwnerIdentityId == ownerGuid)
            .ToListAsync(cancellationToken);

        var allDevices = await db.PeerContactDevices
            .AsNoTracking()
            .Where(d => d.OwnerIdentityId == ownerGuid)
            .ToListAsync(cancellationToken);

        var devicesByPeer = allDevices
            .GroupBy(d => d.RemotePeerId)
            .ToDictionary(g => g.Key, g => g.Select(d => new DeviceId(d.DeviceId)).ToList());

        var result = new List<PeerContact>(entities.Count);
        foreach (var entity in entities)
        {
            var peerId = new Domain.Identities.PublicIdentityId(entity.RemotePeerId);
            var pubKey = entity.PrimaryPublicKey != null && entity.PrimaryPublicKey.Length == 32
                ? IdentityKey.FromSpan(entity.PrimaryPublicKey)
                : null;
            var nickname = ContactNickname.Create(entity.Nickname, peerId);
            devicesByPeer.TryGetValue(entity.RemotePeerId, out var peerDevices);

            result.Add(PeerContact.Rehydrate(
                ownerId,
                peerId,
                nickname,
                (PeerTrustLevel)entity.TrustLevel,
                (ContactState)entity.State,
                entity.CreatedAtUtc,
                entity.LastSeenAtUtc,
                pubKey,
                peerDevices));
        }

        return result;
    }

    public async Task SaveAsync(PeerContact contact, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var attemptedInsert = await UpsertAsync(db, contact, cancellationToken).ConfigureAwait(false);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException) when (attemptedInsert)
        {
            // Loser of a concurrent-insert race on (OwnerIdentityId, RemotePeerId):
            // the row now exists — retry once on a fresh context where the update
            // branch applies idempotently.
            await using var retry = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await UpsertAsync(retry, contact, cancellationToken).ConfigureAwait(false);
            await retry.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <returns><c>true</c> when the insert branch ran (the row was absent at read time).</returns>
    private static async Task<bool> UpsertAsync(
        PercolatorDbContext db, PeerContact contact, CancellationToken cancellationToken)
    {
        var ownerGuid = contact.OwnerIdentityId.Value;
        var remoteGuid = contact.RemotePeerId.Value;
        var pubKeyBytes = contact.PrimaryPublicKey?.Span.ToArray();
        var now = DateTimeOffset.UtcNow;

        var existing = await db.PeerContacts
            .FirstOrDefaultAsync(c => c.OwnerIdentityId == ownerGuid && c.RemotePeerId == remoteGuid, cancellationToken);

        var inserted = false;
        if (existing == null)
        {
            var entity = new PeerContactEntity
            {
                OwnerIdentityId = ownerGuid,
                RemotePeerId = remoteGuid,
                Nickname = contact.Nickname.Value,
                TrustLevel = (int)contact.TrustLevel,
                State = (int)contact.State,
                PrimaryPublicKey = pubKeyBytes,
                CreatedAtUtc = contact.CreatedAtUtc,
                LastSeenAtUtc = contact.LastSeenAtUtc,
                UpdatedAtUtc = now
            };
            await db.PeerContacts.AddAsync(entity, cancellationToken);
            inserted = true;
        }
        else
        {
            existing.Nickname = contact.Nickname.Value;
            existing.TrustLevel = (int)contact.TrustLevel;
            existing.State = (int)contact.State;
            existing.PrimaryPublicKey = pubKeyBytes;
            existing.LastSeenAtUtc = contact.LastSeenAtUtc;
            existing.UpdatedAtUtc = now;
        }

        // Sync registered devices
        var existingDevices = await db.PeerContactDevices
            .Where(d => d.OwnerIdentityId == ownerGuid && d.RemotePeerId == remoteGuid)
            .ToListAsync(cancellationToken);

        var currentDeviceIds = contact.RegisteredDevices.Select(d => d.Value).ToHashSet();
        var existingDeviceIds = existingDevices.Select(d => d.DeviceId).ToHashSet();

        // Add new devices
        foreach (var deviceId in currentDeviceIds.Except(existingDeviceIds))
        {
            await db.PeerContactDevices.AddAsync(new PeerContactDeviceEntity
            {
                OwnerIdentityId = ownerGuid,
                RemotePeerId = remoteGuid,
                DeviceId = deviceId,
                RegisteredAtUtc = now
            }, cancellationToken);
        }

        // Remove deleted devices
        foreach (var toRemove in existingDevices.Where(d => !currentDeviceIds.Contains(d.DeviceId)))
        {
            db.PeerContactDevices.Remove(toRemove);
        }

        return inserted;
    }
}
