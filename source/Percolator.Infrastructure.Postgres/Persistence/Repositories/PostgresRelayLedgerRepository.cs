namespace Percolator.Infrastructure.Postgres.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Postgres.Persistence.Entities;

public sealed class PostgresRelayLedgerRepository : IRelayLedgerRepository
{
    private readonly IDbContextFactory<PercolatorRelayDbContext> _dbContextFactory;

    public PostgresRelayLedgerRepository(IDbContextFactory<PercolatorRelayDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    private async Task<TResult> WithContextAsync<TResult>(CancellationToken cancellationToken, Func<PercolatorRelayDbContext, Task<TResult>> action)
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
                entity.UpdatedAtUtc);
        });
    }

    private static async Task<(IReadOnlyList<RelayMemberEntry> Active, IReadOnlyList<RelayPendingMemberEntry> Pending)> LoadMembersAsync(
        PercolatorRelayDbContext dbContext,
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
                    entity.UpdatedAtUtc));
            }

            return result;
        });
    }

    public async Task SaveAsync(RelayGroupLedger ledger, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ledger);

        var channelIdGuid = ledger.ChannelId.Value;
        var relayGuid = ledger.RelayIdentityId.Value;
        var titleBytes = ledger.EncryptedTitle.Span.ToArray();
        var timerBytes = ledger.EncryptedDisappearingTimer.Span.ToArray();
        var paramsBytes = ledger.PublicParams.Span.ToArray();
        var now = DateTimeOffset.UtcNow;

        await using var dbContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var existing = await dbContext.RelayLedgerEpochs
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.ChannelId == channelIdGuid, cancellationToken);

        if (existing == null)
        {
            dbContext.RelayLedgerEpochs.Add(new RelayLedgerEpochEntity
            {
                ChannelId = channelIdGuid,
                RelayIdentityId = relayGuid,
                CurrentEpoch = ledger.CurrentEpoch.Value,
                EncryptedTitle = titleBytes,
                EncryptedDisappearingTimer = timerBytes,
                ZkPublicParams = paramsBytes,
                UpdatedAtUtc = now
            });
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                // Concurrent first-commit created the head row — this is a lost
                // CommitRosterMutation race, not a storage fault (§3.3).
                throw new DbUpdateConcurrencyException(
                    $"Concurrent ledger creation for channel {channelIdGuid} — retry against the persisted head.", ex);
            }
        }
        else
        {
            // Epoch CAS: the head-row update carries the previously observed
            // CurrentEpoch, so a racing CommitRosterMutation produces a zero-row
            // write instead of a silent lost update (§3.3 of postgres-sql.md).
            var observedEpoch = existing.CurrentEpoch;
            var updated = await dbContext.RelayLedgerEpochs
                .Where(l => l.ChannelId == channelIdGuid && l.CurrentEpoch == observedEpoch)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(e => e.CurrentEpoch, ledger.CurrentEpoch.Value)
                    .SetProperty(e => e.EncryptedTitle, titleBytes)
                    .SetProperty(e => e.EncryptedDisappearingTimer, timerBytes)
                    .SetProperty(e => e.UpdatedAtUtc, now), cancellationToken)
                .ConfigureAwait(false);

            if (updated == 0)
            {
                throw new DbUpdateConcurrencyException(
                    $"Ledger for channel {channelIdGuid} moved past observed epoch {observedEpoch} — concurrent commit, retry required.");
            }
        }

        await dbContext.RelayLedgerActiveMembers
            .Where(r => r.ChannelId == channelIdGuid)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await dbContext.RelayLedgerPendingMembers
            .Where(r => r.ChannelId == channelIdGuid)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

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

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
