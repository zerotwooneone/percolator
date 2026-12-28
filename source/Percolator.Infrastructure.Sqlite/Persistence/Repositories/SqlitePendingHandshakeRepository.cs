using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Serialization;

// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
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
        var payloadBytes = PendingHandshakeEnvelopeSerializer.Serialize(envelope);
        var relayGuid = envelope.RelayIdentityId!.Value.Value;
        var senderDeviceId = envelope.SenderDeviceId.Value;

        var existing = await db.VaultPendingHandshakes
            .FirstOrDefaultAsync(h =>
                h.RecipientIdentityId == recipientGuid &&
                h.RelayIdentityId == relayGuid &&
                h.SenderIdentityId == senderGuid &&
                h.SenderDeviceId == senderDeviceId, ct);

        if (existing == null)
        {
            // Bounded quarantine: an unapproved sender may occupy at most
            // MaxPendingHandshakesPerSender rows per recipient across all relays and
            // devices — beyond the cap the oldest row is zeroized and evicted.
            var evictable = await db.VaultPendingHandshakes
                .Where(h => h.RecipientIdentityId == recipientGuid && h.SenderIdentityId == senderGuid)
                .OrderBy(h => h.CreatedAtUtc)
                .ToListAsync(ct);
            if (evictable.Count >= IPendingHandshakeRepository.MaxPendingHandshakesPerSender)
            {
                var oldest = evictable[0];
                CryptographicOperations.ZeroMemory(oldest.EnvelopePayload);
                await db.VaultPendingHandshakes
                    .Where(h =>
                        h.RecipientIdentityId == oldest.RecipientIdentityId &&
                        h.RelayIdentityId == oldest.RelayIdentityId &&
                        h.SenderIdentityId == oldest.SenderIdentityId &&
                        h.SenderDeviceId == oldest.SenderDeviceId)
                    .ExecuteUpdateAsync(s => s.SetProperty(h => h.EnvelopePayload, new byte[0]), ct)
                    .ConfigureAwait(false);
                db.VaultPendingHandshakes.Remove(oldest);
            }

            var entity = new VaultPendingHandshakeEntity
            {
                RecipientIdentityId = recipientGuid,
                RelayIdentityId = relayGuid,
                SenderIdentityId = senderGuid,
                SenderDeviceId = senderDeviceId,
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

    public async Task<IReadOnlyList<InboundHandshakeEnvelope>> GetPendingHandshakesAsync(Domain.Identities.PublicIdentityId recipientId, Domain.Identities.PublicIdentityId senderId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var recipientGuid = recipientId.Value;
        var senderGuid = senderId.Value;

        var entities = await db.VaultPendingHandshakes
            .AsNoTracking()
            .Where(h => h.RecipientIdentityId == recipientGuid && h.SenderIdentityId == senderGuid)
            .OrderBy(h => h.CreatedAtUtc)
            .ToListAsync(ct);

        var envelopes = new List<InboundHandshakeEnvelope>(entities.Count);
        foreach (var entity in entities)
        {
            if (entity.EnvelopePayload.Length == 0)
            {
                continue;
            }

            envelopes.Add(PendingHandshakeEnvelopeSerializer.Deserialize(recipientId, senderId, entity.EnvelopePayload));
        }

        return envelopes;
    }

    public async Task DeletePendingHandshakesAsync(Domain.Identities.PublicIdentityId recipientId, Domain.Identities.PublicIdentityId senderId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var recipientGuid = recipientId.Value;
        var senderGuid = senderId.Value;

        var existing = await db.VaultPendingHandshakes
            .Where(h => h.RecipientIdentityId == recipientGuid && h.SenderIdentityId == senderGuid)
            .ToListAsync(ct);

        if (existing.Count == 0)
        {
            return;
        }

        foreach (var entity in existing)
        {
            CryptographicOperations.ZeroMemory(entity.EnvelopePayload);
        }

        // Zeroize the stored rows — EF issues DELETE-only on Remove, so without the
        // UPDATE the freed cells keep the serialized key material.
        await db.VaultPendingHandshakes
            .Where(h => h.RecipientIdentityId == recipientGuid && h.SenderIdentityId == senderGuid)
            .ExecuteUpdateAsync(s => s.SetProperty(h => h.EnvelopePayload, new byte[0]), ct)
            .ConfigureAwait(false);
        db.VaultPendingHandshakes.RemoveRange(existing);
        await db.SaveChangesAsync(ct);
    }
}
