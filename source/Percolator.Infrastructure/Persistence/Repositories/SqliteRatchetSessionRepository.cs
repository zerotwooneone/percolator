using Percolator.Application.Ports;

// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqliteRatchetSessionRepository : IRatchetSessionRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqliteRatchetSessionRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<DirectRatchetSession?> GetSessionAsync(
        Domain.Identities.PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        Domain.Identities.PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayEndpoint);
        var endpointValue = relayEndpoint.Value;
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var remoteGuid = remotePeerId.Value;

        var entity = await db.VaultRatchetSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                s => s.OwnerIdentityId == ownerGuid &&
                     s.OwnerDeviceId == ownerDeviceId.Value &&
                     s.RemotePeerId == remoteGuid &&
                     s.RemoteDeviceId == remoteDeviceId.Value &&
                     s.RelayEndpoint == endpointValue,
                ct);

        if (entity == null)
        {
            return null;
        }

        var rootKey = entity.RootKey.Length > 0 ? ChainKey.FromSpan(entity.RootKey) : null;
        var sendKey = entity.SendChainKey != null && entity.SendChainKey.Length > 0 ? ChainKey.FromSpan(entity.SendChainKey) : null;
        var recvKey = entity.RecvChainKey != null && entity.RecvChainKey.Length > 0 ? ChainKey.FromSpan(entity.RecvChainKey) : null;
        var localPriv = entity.LocalEphemeralPriv != null && entity.LocalEphemeralPriv.Length > 0 ? EphemeralPrivateKey.FromSpan(entity.LocalEphemeralPriv) : null;
        var localPub = entity.LocalEphemeralPub != null && entity.LocalEphemeralPub.Length > 0 ? DhPublicKey.FromSpan(entity.LocalEphemeralPub) : null;
        var remotePub = entity.RemoteEphemeralPub != null && entity.RemoteEphemeralPub.Length > 0 ? DhPublicKey.FromSpan(entity.RemoteEphemeralPub) : null;

        var skippedKeys = DeserializeSkippedKeys(entity.RatchetStateBlob);
        var sessionId = SessionId.Parse(entity.SessionId, null);

        return DirectRatchetSession.Rehydrate(
            new Domain.Identities.PublicIdentityId(entity.OwnerIdentityId),
            new DeviceId(entity.OwnerDeviceId),
            new Domain.Identities.PublicIdentityId(entity.RemotePeerId),
            new DeviceId(entity.RemoteDeviceId),
            rootKey,
            sendKey,
            recvKey,
            remotePub,
            localPriv,
            localPub,
            entity.SendingCounter,
            entity.ReceivingCounter,
            entity.PreviousChainLength,
            sessionId,
            skippedKeys);
    }

    public async Task SaveSessionAsync(DirectRatchetSession session, RelayEndpoint relayEndpoint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(relayEndpoint);
        var endpointValue = relayEndpoint.Value;
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var ownerGuid = session.OwnerIdentityId.Value;
        var remoteGuid = session.RemotePeerId.Value;
        var sessionIdStr = session.Id.ToString();
        var ownerDevVal = session.OwnerDeviceId.Value;
        var remoteDevVal = session.RemoteDeviceId.Value;

        var snapshot = session.ExportSnapshot();
        var rootBytes = snapshot.RootKeyBytes ?? Array.Empty<byte>();
        var sendBytes = snapshot.SendingChainKeyBytes;
        var recvBytes = snapshot.ReceivingChainKeyBytes;
        var privBytes = snapshot.LocalEphemeralPrivateKeyBytes;
        var localPubBytes = snapshot.LocalEphemeralPublicKey != null ? snapshot.LocalEphemeralPublicKey.Span.ToArray() : null;
        var remotePubBytes = snapshot.RemoteEphemeralPublicKey != null ? snapshot.RemoteEphemeralPublicKey.Span.ToArray() : null;
        var stateBlob = SerializeSkippedKeys(snapshot.SkippedMessageKeys);

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var existing = await db.VaultRatchetSessions
            .FirstOrDefaultAsync(s => s.SessionId == sessionIdStr, ct);

        // Evict any superseded session on this route (same relay only — sessions on
        // other relays are independent and must not be evicted)
        var superseded = await db.VaultRatchetSessions
            .Where(s => s.OwnerIdentityId == ownerGuid &&
                        s.OwnerDeviceId == ownerDevVal &&
                        s.RemotePeerId == remoteGuid &&
                        s.RemoteDeviceId == remoteDevVal &&
                        s.RelayEndpoint == endpointValue &&
                        s.SessionId != sessionIdStr)
            .ToListAsync(ct);

        if (superseded.Count > 0)
        {
            db.VaultRatchetSessions.RemoveRange(superseded);
        }

        if (existing == null)
        {
            var entity = new VaultRatchetSessionEntity
            {
                SessionId = sessionIdStr,
                OwnerIdentityId = ownerGuid,
                OwnerDeviceId = ownerDevVal,
                RemotePeerId = remoteGuid,
                RemoteDeviceId = remoteDevVal,
                RelayEndpoint = endpointValue,
                RootKey = rootBytes,
                SendChainKey = sendBytes,
                RecvChainKey = recvBytes,
                LocalEphemeralPriv = privBytes,
                LocalEphemeralPub = localPubBytes,
                RemoteEphemeralPub = remotePubBytes,
                SendingCounter = session.SendingCounter,
                ReceivingCounter = session.ReceivingCounter,
                PreviousChainLength = session.PreviousSendingChainLength,
                RatchetStateBlob = stateBlob,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            await db.VaultRatchetSessions.AddAsync(entity, ct);
        }
        else
        {
            existing.OwnerIdentityId = ownerGuid;
            existing.OwnerDeviceId = ownerDevVal;
            existing.RemotePeerId = remoteGuid;
            existing.RemoteDeviceId = remoteDevVal;
            existing.RelayEndpoint = endpointValue;
            existing.RootKey = rootBytes;
            existing.SendChainKey = sendBytes;
            existing.RecvChainKey = recvBytes;
            existing.LocalEphemeralPriv = privBytes;
            existing.LocalEphemeralPub = localPubBytes;
            existing.RemoteEphemeralPub = remotePubBytes;
            existing.SendingCounter = session.SendingCounter;
            existing.ReceivingCounter = session.ReceivingCounter;
            existing.PreviousChainLength = session.PreviousSendingChainLength;
            existing.RatchetStateBlob = stateBlob;
            existing.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteSessionAsync(
        Domain.Identities.PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        Domain.Identities.PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayEndpoint);
        var endpointValue = relayEndpoint.Value;
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var remoteGuid = remotePeerId.Value;

        var matches = await db.VaultRatchetSessions
            .Where(s => s.OwnerIdentityId == ownerGuid &&
                        s.OwnerDeviceId == ownerDeviceId.Value &&
                        s.RemotePeerId == remoteGuid &&
                        s.RemoteDeviceId == remoteDeviceId.Value &&
                        s.RelayEndpoint == endpointValue)
            .ToListAsync(ct);

        if (matches.Count > 0)
        {
            db.VaultRatchetSessions.RemoveRange(matches);
            await db.SaveChangesAsync(ct);
        }
    }

    private static byte[]? SerializeSkippedKeys(IReadOnlyDictionary<uint, byte[]> skippedKeys)
    {
        if (skippedKeys == null || skippedKeys.Count == 0) return null;

        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);
        writer.Write(skippedKeys.Count);
        foreach (var (counter, keyBytes) in skippedKeys)
        {
            writer.Write(counter);
            writer.Write(keyBytes.Length);
            writer.Write(keyBytes);
        }
        return ms.ToArray();
    }

    private static List<KeyValuePair<uint, MessageKey>>? DeserializeSkippedKeys(byte[]? blob)
    {
        if (blob == null || blob.Length < 4) return null;

        using var ms = new MemoryStream(blob);
        using var reader = new BinaryReader(ms);
        int count = reader.ReadInt32();
        var list = new List<KeyValuePair<uint, MessageKey>>(count);
        for (int i = 0; i < count; i++)
        {
            uint counter = reader.ReadUInt32();
            int len = reader.ReadInt32();
            byte[] keyBytes = reader.ReadBytes(len);
            list.Add(new KeyValuePair<uint, MessageKey>(counter, MessageKey.FromSpan(keyBytes)));
        }
        return list;
    }
}
