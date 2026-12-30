// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqliteRelayLedgerRepository : IRelayLedgerRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqliteRelayLedgerRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    private async Task<TResult> WithContextAsync<TResult>(CancellationToken cancellationToken, Func<PercolatorDbContext, Task<TResult>> action)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await action(db).ConfigureAwait(false);
    }

    public Task<RelayGroupLedger?> GetByChannelIdAsync(ChannelId channelId, CancellationToken cancellationToken = default)
    {
        var channelIdGuid = channelId.Value;

        return WithContextAsync(cancellationToken, async dbContext =>
        {
            var entity = await dbContext.RelayLedgerEpochs
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.ChannelId == channelIdGuid, cancellationToken);

            if (entity == null)
            {
                return null;
            }

            var (active, pending) = await LoadMembersAsync(dbContext, channelIdGuid, cancellationToken);

            return RelayGroupLedger.Rehydrate(
                channelId,
                new Domain.Identities.PublicIdentityId(entity.RelayIdentityId),
                new EpochNumber(entity.CurrentEpoch),
                EncryptedFieldBytes.FromSpan(entity.EncryptedTitle),
                EncryptedFieldBytes.FromSpan(entity.EncryptedDisappearingTimer),
                ZkGroupPublicParams.FromSpan(entity.ZkPublicParams),
                active,
                pending,
                entity.UpdatedAtUtc,
                entity.EncryptedAvatar is { Length: > 0 } ? EncryptedFieldBytes.FromSpan(entity.EncryptedAvatar) : null,
                entity.EncryptedDescription is { Length: > 0 } ? EncryptedFieldBytes.FromSpan(entity.EncryptedDescription) : null);
        });
    }

    private static async Task<(IReadOnlyList<RelayMemberEntry> Active, IReadOnlyList<RelayPendingMemberEntry> Pending)> LoadMembersAsync(
        PercolatorDbContext dbContext,
        Guid channelIdGuid,
        CancellationToken cancellationToken)
    {
        var activeRows = await dbContext.RelayLedgerActiveMembers
            .AsNoTracking()
            .Where(r => r.ChannelId == channelIdGuid)
            .ToListAsync(cancellationToken);

        var pendingRows = await dbContext.RelayLedgerPendingMembers
            .AsNoTracking()
            .Where(r => r.ChannelId == channelIdGuid)
            .ToListAsync(cancellationToken);

        var active = activeRows.Select(r => new RelayMemberEntry(
            UuidCiphertextBytes.FromSpan(r.UuidCiphertext),
            (ChannelRole)r.Role,
            new EpochNumber(r.JoinedAtEpoch),
            r.JoinedAtUtc,
            r.EncryptedProfileCredential is { Length: > 0 }
                ? EncryptedFieldBytes.FromSpan(r.EncryptedProfileCredential)
                : null)).ToArray();

        var pending = pendingRows.Select(r => new RelayPendingMemberEntry(
            UuidCiphertextBytes.FromSpan(r.UuidCiphertext),
            (ChannelRole)r.Role,
            UuidCiphertextBytes.FromSpan(r.AddedByCiphertext),
            r.InvitedAtUtc)).ToArray();

        return (active, pending);
    }

    public Task<IReadOnlyList<RelayGroupLedger>> GetAllForRelayAsync(Domain.Identities.PublicIdentityId relayIdentityId, CancellationToken cancellationToken = default)
    {
        var relayGuid = relayIdentityId.Value;

        return WithContextAsync<IReadOnlyList<RelayGroupLedger>>(cancellationToken, async dbContext =>
        {
            var entities = await dbContext.RelayLedgerEpochs
                .AsNoTracking()
                .Where(l => l.RelayIdentityId == relayGuid)
                .ToListAsync(cancellationToken);

            var result = new List<RelayGroupLedger>(entities.Count);
            foreach (var entity in entities)
            {
                var (active, pending) = await LoadMembersAsync(dbContext, entity.ChannelId, cancellationToken);

                result.Add(RelayGroupLedger.Rehydrate(
                    new ChannelId(entity.ChannelId),
                    relayIdentityId,
                    new EpochNumber(entity.CurrentEpoch),
                    EncryptedFieldBytes.FromSpan(entity.EncryptedTitle),
                    EncryptedFieldBytes.FromSpan(entity.EncryptedDisappearingTimer),
                    ZkGroupPublicParams.FromSpan(entity.ZkPublicParams),
                    active,
                    pending,
                    entity.UpdatedAtUtc,
                    entity.EncryptedAvatar is { Length: > 0 } ? EncryptedFieldBytes.FromSpan(entity.EncryptedAvatar) : null,
                    entity.EncryptedDescription is { Length: > 0 } ? EncryptedFieldBytes.FromSpan(entity.EncryptedDescription) : null));
            }

            return result;
        });
    }

    public Task<DomainResult> SaveAsync(RelayGroupLedger ledger, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ledger);

        var channelIdGuid = ledger.ChannelId.Value;
        var relayGuid = ledger.RelayIdentityId.Value;
        var titleBytes = ledger.EncryptedTitle.Span.ToArray();
        var timerBytes = ledger.EncryptedDisappearingTimer.Span.ToArray();
        var avatarBytes = ledger.EncryptedAvatar?.Span.ToArray();
        var descriptionBytes = ledger.EncryptedDescription?.Span.ToArray();
        var paramsBytes = ledger.PublicParams.Span.ToArray();
        var now = DateTimeOffset.UtcNow;

        return WithContextAsync(cancellationToken, async dbContext =>
        {
            await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var existing = await dbContext.RelayLedgerEpochs
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.ChannelId == channelIdGuid, cancellationToken);

            try
            {
                if (existing == null)
                {
                    dbContext.RelayLedgerEpochs.Add(new RelayLedgerEpochEntity
                    {
                        ChannelId = channelIdGuid,
                        RelayIdentityId = relayGuid,
                        CurrentEpoch = ledger.CurrentEpoch.Value,
                        EncryptedTitle = titleBytes,
                        EncryptedDisappearingTimer = timerBytes,
                        EncryptedAvatar = avatarBytes,
                        EncryptedDescription = descriptionBytes,
                        ZkPublicParams = paramsBytes,
                        UpdatedAtUtc = now
                    });
                    await dbContext.SaveChangesAsync(cancellationToken);
                }
                else
                {
                    // Epoch CAS — parity with the Postgres adapter: ledger epochs are
                    // strictly advancing, so the head-row update is guarded by
                    // monotonicity. A racing or stale commit yields a zero-row write
                    // instead of a silent lost update.
                    var updated = await dbContext.RelayLedgerEpochs
                        .Where(l => l.ChannelId == channelIdGuid && l.CurrentEpoch < ledger.CurrentEpoch.Value)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(e => e.CurrentEpoch, ledger.CurrentEpoch.Value)
                            .SetProperty(e => e.EncryptedTitle, titleBytes)
                            .SetProperty(e => e.EncryptedDisappearingTimer, timerBytes)
                            .SetProperty(e => e.EncryptedAvatar, avatarBytes)
                            .SetProperty(e => e.EncryptedDescription, descriptionBytes)
                            .SetProperty(e => e.UpdatedAtUtc, now), cancellationToken)
                        .ConfigureAwait(false);

                    if (updated == 0)
                    {
                        return DomainResult.Failure(new DomainError(
                            DomainErrorCodes.EpochConflict,
                            $"Ledger for channel {channelIdGuid} already at epoch ≥ {ledger.CurrentEpoch.Value} — stale or concurrent commit, retry required."));
                    }
                }
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is Microsoft.Data.Sqlite.SqliteException
                { SqliteErrorCode: 19 or 5 or 6 })
            {
                // CONSTRAINT on first-commit insert, or BUSY/LOCKED write contention —
                // a racing commit won; retriable, not a storage fault.
                return DomainResult.Failure(new DomainError(
                    DomainErrorCodes.EpochConflict,
                    $"Concurrent ledger commit for channel {channelIdGuid} — retry against the persisted head."));
            }

            var existingActive = await dbContext.RelayLedgerActiveMembers
                .Where(r => r.ChannelId == channelIdGuid)
                .ToListAsync(cancellationToken);
            dbContext.RelayLedgerActiveMembers.RemoveRange(existingActive);

            var existingPending = await dbContext.RelayLedgerPendingMembers
                .Where(r => r.ChannelId == channelIdGuid)
                .ToListAsync(cancellationToken);
            dbContext.RelayLedgerPendingMembers.RemoveRange(existingPending);

            foreach (var member in ledger.ActiveMembers.Values)
            {
                dbContext.RelayLedgerActiveMembers.Add(new RelayLedgerActiveMemberEntity
                {
                    ChannelId = channelIdGuid,
                    UuidCiphertext = member.UuidCiphertext.Span.ToArray(),
                    Role = (int)member.Role,
                    JoinedAtEpoch = member.JoinedAtEpoch.Value,
                    JoinedAtUtc = member.JoinedAtUtc,
                    EncryptedProfileCredential = member.EncryptedProfileCredential?.Span.ToArray()
                });
            }

            foreach (var pending in ledger.PendingMembers.Values)
            {
                dbContext.RelayLedgerPendingMembers.Add(new RelayLedgerPendingMemberEntity
                {
                    ChannelId = channelIdGuid,
                    UuidCiphertext = pending.UuidCiphertext.Span.ToArray(),
                    Role = (int)pending.Role,
                    AddedByCiphertext = pending.AddedByCiphertext.Span.ToArray(),
                    InvitedAtUtc = pending.InvitedAtUtc
                });
            }

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is Microsoft.Data.Sqlite.SqliteException
                { SqliteErrorCode: 19 or 5 or 6 })
            {
                return DomainResult.Failure(new DomainError(
                    DomainErrorCodes.EpochConflict,
                    $"Concurrent ledger commit for channel {channelIdGuid} — retry against the persisted head."));
            }

            return DomainResult.Success();
        });
    }
}
