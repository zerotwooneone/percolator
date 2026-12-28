using Percolator.Application.Ports;

// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Serialization;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Single-blob persistence for <see cref="DirectRatchetSessionRecord"/> — one atomic row
/// per (owner, owner-device, peer, peer-device, relay-identity) tuple holding the active
/// session, newest-first archive, and Tahini state (libsignal <c>RecordStructure</c> parity).
/// </summary>
public sealed class SqliteRatchetSessionRepository : IRatchetSessionRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqliteRatchetSessionRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<DirectRatchetSessionRecord?> GetRecordAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var remoteGuid = remotePeerId.Value;
        var relayGuid = relayIdentityId.Value;

        var entity = await db.VaultRatchetSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                s => s.OwnerIdentityId == ownerGuid &&
                     s.OwnerDeviceId == ownerDeviceId.Value &&
                     s.RemotePeerId == remoteGuid &&
                     s.RemoteDeviceId == remoteDeviceId.Value &&
                     s.RelayIdentityId == relayGuid,
                ct);

        if (entity == null)
        {
            return null;
        }

        return RatchetSessionRecordStorageSerializer.Deserialize(
            entity.RecordBytes, ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId);
    }

    public async Task SaveRecordAsync(DirectRatchetSessionRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var recordBytes = RatchetSessionRecordStorageSerializer.Serialize(record);
        var ownerGuid = record.OwnerIdentityId.Value;
        var ownerDevice = record.OwnerDeviceId.Value;
        var remoteGuid = record.RemotePeerId.Value;
        var remoteDevice = record.RemoteDeviceId.Value;
        var relayGuid = record.RelayIdentityId.Value;

        var entity = await db.VaultRatchetSessions
            .FirstOrDefaultAsync(
                s => s.OwnerIdentityId == ownerGuid &&
                     s.OwnerDeviceId == ownerDevice &&
                     s.RemotePeerId == remoteGuid &&
                     s.RemoteDeviceId == remoteDevice &&
                     s.RelayIdentityId == relayGuid,
                ct);

        if (entity == null)
        {
            await db.VaultRatchetSessions.AddAsync(new VaultRatchetSessionEntity
            {
                OwnerIdentityId = ownerGuid,
                OwnerDeviceId = ownerDevice,
                RemotePeerId = remoteGuid,
                RemoteDeviceId = remoteDevice,
                RelayIdentityId = relayGuid,
                RecordBytes = recordBytes,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            }, ct);
        }
        else
        {
            entity.RecordBytes = recordBytes;
            entity.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteRecordAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var remoteGuid = remotePeerId.Value;
        var relayGuid = relayIdentityId.Value;

        // Zeroize the stored secret blob before row removal (defense in depth on SQLCipher pages).
        await db.VaultRatchetSessions
            .Where(s => s.OwnerIdentityId == ownerGuid &&
                        s.OwnerDeviceId == ownerDeviceId.Value &&
                        s.RemotePeerId == remoteGuid &&
                        s.RemoteDeviceId == remoteDeviceId.Value &&
                        s.RelayIdentityId == relayGuid)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.RecordBytes, new byte[32]), ct);

        await db.VaultRatchetSessions
            .Where(s => s.OwnerIdentityId == ownerGuid &&
                        s.OwnerDeviceId == ownerDeviceId.Value &&
                        s.RemotePeerId == remoteGuid &&
                        s.RemoteDeviceId == remoteDeviceId.Value &&
                        s.RelayIdentityId == relayGuid)
            .ExecuteDeleteAsync(ct);
    }

    public async Task<bool> HasActiveSessionAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        var record = await GetRecordAsync(ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId, ct).ConfigureAwait(false);
        return record?.ActiveSession != null;
    }
}
