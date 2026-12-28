// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// SQLite-backed <see cref="IPendingIngressStore"/> using a short-lived
/// <see cref="PercolatorDbContext"/> per operation (ops table, no encryption-at-rest beyond the
/// vault key — rows hold ciphertext only, per DEP-INFRA-VOLATILE-ZEROIZATION).
/// SequenceNumber is assigned at insert so replay preserves relay receive order.
/// </summary>
public sealed class SqlitePendingIngressStore : IPendingIngressStore
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlitePendingIngressStore(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<PendingIngressRecord> UpsertAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        DeviceId recipientDeviceId,
        QueuedMailboxEnvelope envelope,
        CancellationToken ct = default)
    {
        if (!ownerId.IsValid)
        {
            throw new ArgumentException("Owner identity ID must be valid.", nameof(ownerId));
        }

        if (!relayIdentityId.IsValid)
        {
            throw new ArgumentException("Relay identity ID must be valid.", nameof(relayIdentityId));
        }

        ArgumentNullException.ThrowIfNull(envelope);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var ownerGuid = ownerId.Value;
        var relayGuid = relayIdentityId.Value;
        var queueId = envelope.QueueId.Value;

        var existing = await db.OpsPendingIngressEnvelopes
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.OwnerIdentityId == ownerGuid && e.RelayIdentityId == relayGuid && e.QueueId == queueId, ct)
            .ConfigureAwait(false);
        if (existing != null)
        {
            return ToRecord(existing);
        }

        var entity = new OpsPendingIngressEnvelopeEntity
        {
            OwnerIdentityId = ownerGuid,
            RelayIdentityId = relayGuid,
            RecipientDeviceId = recipientDeviceId.Value,
            QueueId = queueId,
            RoutingToken = envelope.Envelope.Recipient.OwnerIdentityId.ToByteArray(),
            Ciphertext = envelope.Envelope.Ciphertext.ToArray(),
            EnqueuedAtUtc = envelope.Envelope.EnqueuedAtUtc,
            ExpiresAtUtc = envelope.Envelope.ExpiresAtUtc,
            Attempts = 0,
        };

        db.OpsPendingIngressEnvelopes.Add(entity);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            // Lost a concurrent insert on the dedup unique index — the canonical row wins.
            db.Entry(entity).State = EntityState.Detached;
            existing = await db.OpsPendingIngressEnvelopes
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.OwnerIdentityId == ownerGuid && e.RelayIdentityId == relayGuid && e.QueueId == queueId, ct)
                .ConfigureAwait(false);
            if (existing != null)
            {
                return ToRecord(existing);
            }
            throw;
        }

        return ToRecord(entity);
    }

    public async Task<PendingIngressRecord?> GetAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        MailboxQueueId queueId,
        CancellationToken ct = default)
    {
        if (!ownerId.IsValid)
        {
            throw new ArgumentException("Owner identity ID must be valid.", nameof(ownerId));
        }

        if (!relayIdentityId.IsValid)
        {
            throw new ArgumentException("Relay identity ID must be valid.", nameof(relayIdentityId));
        }

        ArgumentNullException.ThrowIfNull(queueId);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var relayGuid = relayIdentityId.Value;
        var entity = await db.OpsPendingIngressEnvelopes
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.OwnerIdentityId == ownerGuid && e.RelayIdentityId == relayGuid && e.QueueId == queueId.Value, ct)
            .ConfigureAwait(false);
        return entity != null ? ToRecord(entity) : null;
    }

    public async Task<IReadOnlyList<PendingIngressRecord>> ListByTargetAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        DeviceId recipientDeviceId,
        CancellationToken ct = default)
    {
        if (!ownerId.IsValid)
        {
            throw new ArgumentException("Owner identity ID must be valid.", nameof(ownerId));
        }

        if (!relayIdentityId.IsValid)
        {
            throw new ArgumentException("Relay identity ID must be valid.", nameof(relayIdentityId));
        }

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var relayGuid = relayIdentityId.Value;
        var deviceId = recipientDeviceId.Value;
        var rows = await db.OpsPendingIngressEnvelopes
            .AsNoTracking()
            .Where(e => e.OwnerIdentityId == ownerGuid && e.RelayIdentityId == relayGuid && e.RecipientDeviceId == deviceId)
            .OrderBy(e => e.SequenceNumber)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows.Select(ToRecord).ToList();
    }

    public async Task DeleteAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        MailboxQueueId queueId,
        CancellationToken ct = default)
    {
        if (!ownerId.IsValid)
        {
            throw new ArgumentException("Owner identity ID must be valid.", nameof(ownerId));
        }

        if (!relayIdentityId.IsValid)
        {
            throw new ArgumentException("Relay identity ID must be valid.", nameof(relayIdentityId));
        }

        ArgumentNullException.ThrowIfNull(queueId);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var ownerGuid = ownerId.Value;
        var relayGuid = relayIdentityId.Value;
        var entity = await db.OpsPendingIngressEnvelopes
            .FirstOrDefaultAsync(e => e.OwnerIdentityId == ownerGuid && e.RelayIdentityId == relayGuid && e.QueueId == queueId.Value, ct)
            .ConfigureAwait(false);
        if (entity == null)
        {
            return;
        }

        // Zeroize the tracked copy AND the stored row — EF issues DELETE-only on
        // Remove, so without the UPDATE the freed cell keeps the ciphertext.
        CryptographicOperations.ZeroMemory(entity.Ciphertext);
        await db.OpsPendingIngressEnvelopes
            .Where(e => e.OwnerIdentityId == ownerGuid && e.RelayIdentityId == relayGuid && e.QueueId == queueId.Value)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Ciphertext, new byte[0]), ct)
            .ConfigureAwait(false);
        // ExecuteDelete: a concurrent drain may have already removed the row — a tracked
        // Remove+SaveChanges would fault on 0 affected rows and abort the drain loop.
        await db.OpsPendingIngressEnvelopes
            .Where(e => e.OwnerIdentityId == ownerGuid && e.RelayIdentityId == relayGuid && e.QueueId == queueId.Value)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task RecordTransientFailureAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        MailboxQueueId queueId,
        DomainError error,
        CancellationToken ct = default)
    {
        if (!ownerId.IsValid)
        {
            throw new ArgumentException("Owner identity ID must be valid.", nameof(ownerId));
        }

        if (!relayIdentityId.IsValid)
        {
            throw new ArgumentException("Relay identity ID must be valid.", nameof(relayIdentityId));
        }

        ArgumentNullException.ThrowIfNull(queueId);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var ownerGuid = ownerId.Value;
        var relayGuid = relayIdentityId.Value;
        // ExecuteUpdate: the row may be deleted by a concurrent drain between read and
        // write — a tracked update would fault on 0 affected rows. Missing row = no-op.
        await db.OpsPendingIngressEnvelopes
            .Where(e => e.OwnerIdentityId == ownerGuid && e.RelayIdentityId == relayGuid && e.QueueId == queueId.Value)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Attempts, e => e.Attempts + 1)
                .SetProperty(e => e.LastErrorCode, error.Code)
                .SetProperty(e => e.LastErrorDescription, error.Description), ct)
            .ConfigureAwait(false);
    }

    private static PendingIngressRecord ToRecord(OpsPendingIngressEnvelopeEntity entity)
    {
        var queueId = MailboxQueueId.Parse(entity.QueueId);
        // EnvelopeId is local metadata — a fresh one is generated on rehydration; the
        // spool's dedup key is QueueId, which persists.
        var envelope = new MailboxEnvelope(
            EnvelopeId.New(),
            new RelayDeviceAccountId(new PublicIdentityId(entity.OwnerIdentityId), new DeviceId(entity.RecipientDeviceId)),
            entity.Ciphertext,
            entity.EnqueuedAtUtc,
            entity.ExpiresAtUtc);
        var lastError = entity.LastErrorCode is null
            ? (DomainError?)null
            : new DomainError(entity.LastErrorCode, entity.LastErrorDescription ?? string.Empty);

        return new PendingIngressRecord(
            queueId,
            new QueuedMailboxEnvelope(queueId, envelope),
            entity.Attempts,
            lastError);
    }
}
