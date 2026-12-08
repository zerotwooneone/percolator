using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Domain.Security.ValueObjects;

// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqlitePendingHandshakeRepository : IPendingHandshakeRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlitePendingHandshakeRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task SavePendingHandshakeAsync(Domain.Identities.PublicIdentityId recipientId, Domain.Identities.PublicIdentityId senderId, InboundHandshakeEnvelope envelope, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var recipientGuid = recipientId.Value;
        var senderGuid = senderId.Value;
        var payloadBytes = SerializeEnvelope(envelope);

        var existing = await db.VaultPendingHandshakes
            .FirstOrDefaultAsync(h => h.RecipientIdentityId == recipientGuid && h.SenderIdentityId == senderGuid, ct);

        if (existing == null)
        {
            var entity = new VaultPendingHandshakeEntity
            {
                RecipientIdentityId = recipientGuid,
                SenderIdentityId = senderGuid,
                EnvelopePayload = payloadBytes,
                CreatedAtUtc = envelope.ReceivedAtUtc
            };
            await db.VaultPendingHandshakes.AddAsync(entity, ct);
        }
        else
        {
            existing.EnvelopePayload = payloadBytes;
            existing.CreatedAtUtc = envelope.ReceivedAtUtc;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<InboundHandshakeEnvelope?> GetPendingHandshakeAsync(Domain.Identities.PublicIdentityId recipientId, Domain.Identities.PublicIdentityId senderId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var recipientGuid = recipientId.Value;
        var senderGuid = senderId.Value;

        var entity = await db.VaultPendingHandshakes
            .AsNoTracking()
            .FirstOrDefaultAsync(h => h.RecipientIdentityId == recipientGuid && h.SenderIdentityId == senderGuid, ct);

        if (entity == null || entity.EnvelopePayload.Length == 0)
        {
            return null;
        }

        return DeserializeEnvelope(recipientId, senderId, entity.EnvelopePayload);
    }

    public async Task DeletePendingHandshakeAsync(Domain.Identities.PublicIdentityId recipientId, Domain.Identities.PublicIdentityId senderId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var recipientGuid = recipientId.Value;
        var senderGuid = senderId.Value;

        var existing = await db.VaultPendingHandshakes
            .FirstOrDefaultAsync(h => h.RecipientIdentityId == recipientGuid && h.SenderIdentityId == senderGuid, ct);

        if (existing != null)
        {
            db.VaultPendingHandshakes.Remove(existing);
            await db.SaveChangesAsync(ct);
        }
    }

    private static byte[] SerializeEnvelope(InboundHandshakeEnvelope env)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);

        writer.Write(env.SenderDeviceId.Value);
        writer.Write(env.SenderIdentityKey.Span);
        writer.Write(env.SenderEphemeralKey.Span);
        writer.Write(env.SignedPreKeyId);
        writer.Write(env.OneTimePreKeyId.HasValue);
        if (env.OneTimePreKeyId.HasValue)
        {
            writer.Write(env.OneTimePreKeyId.Value);
        }

        writer.Write(env.PqPreKeyId.Value);
        writer.Write(env.PqKemCiphertext.Span);
        writer.Write(env.EncryptedPayload.Length);
        writer.Write(env.EncryptedPayload.Span);
        writer.Write(env.ReceivedAtUtc.ToUnixTimeMilliseconds());

        return ms.ToArray();
    }

    private static InboundHandshakeEnvelope DeserializeEnvelope(Domain.Identities.PublicIdentityId recipientId, Domain.Identities.PublicIdentityId senderId, byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var reader = new BinaryReader(ms);

        var deviceId = new DeviceId(reader.ReadUInt32());
        var identityKey = IdentityKey.FromSpan(reader.ReadBytes(32));
        var ephemeralKey = DhPublicKey.FromSpan(reader.ReadBytes(32));
        var signedPreKeyId = reader.ReadUInt32();
        bool hasOpk = reader.ReadBoolean();
        uint? opkId = hasOpk ? reader.ReadUInt32() : null;

        var pqPreKeyId = new PqPreKeyId(reader.ReadUInt32());
        var pqKemCiphertext = PqKemCiphertextBytes.FromSpan(reader.ReadBytes(1569));
        int payloadLen = reader.ReadInt32();
        byte[] payloadBytes = reader.ReadBytes(payloadLen);
        long unixMs = reader.ReadInt64();
        var receivedAt = DateTimeOffset.FromUnixTimeMilliseconds(unixMs);

        return new InboundHandshakeEnvelope(
            recipientId,
            senderId,
            deviceId,
            identityKey,
            ephemeralKey,
            signedPreKeyId,
            opkId,
            pqPreKeyId,
            pqKemCiphertext,
            payloadBytes,
            receivedAt);
    }
}
