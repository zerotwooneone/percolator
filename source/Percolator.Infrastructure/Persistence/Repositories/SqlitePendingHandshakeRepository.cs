using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Serialization;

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
        var payloadBytes = PendingHandshakeEnvelopeSerializer.Serialize(envelope);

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

        return PendingHandshakeEnvelopeSerializer.Deserialize(recipientId, senderId, entity.EnvelopePayload);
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

}
