namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqliteRelayLedgerRepository : IRelayLedgerRepository
{
    private readonly IDbContextFactory<PercolatorDbContext>? _contextFactory;
    private readonly PercolatorDbContext? _dbContext;

    [ActivatorUtilitiesConstructor]
    public SqliteRelayLedgerRepository(PercolatorDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public SqliteRelayLedgerRepository(IDbContextFactory<PercolatorDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    private async Task<TResult> WithContextAsync<TResult>(Func<PercolatorDbContext, Task<TResult>> action)
    {
        if (_contextFactory != null)
        {
            await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
            return await action(context).ConfigureAwait(false);
        }

        return await action(_dbContext!).ConfigureAwait(false);
    }

    public Task<RelayGroupLedger?> GetByChannelIdAsync(ChannelId channelId, CancellationToken cancellationToken = default)
    {
        var channelIdGuid = channelId.Value;

        return WithContextAsync(async dbContext =>
        {
            var entity = await dbContext.RelayLedgerEpochs
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.ChannelId == channelIdGuid, cancellationToken);

            if (entity == null)
            {
                return null;
            }

            var rosterBlob = EncryptedEntriesBlob.FromSpan(entity.EncryptedRosterBlob);
            var publicParams = ZkGroupPublicParams.FromSpan(entity.ZkPublicParams);
            var roleSets = await LoadRoleSetsAsync(dbContext, channelIdGuid, cancellationToken);

            return RelayGroupLedger.Rehydrate(
                channelId,
                new Domain.Identities.PublicIdentityId(entity.RelayIdentityId),
                new EpochNumber(entity.CurrentEpoch),
                rosterBlob,
                publicParams,
                roleSets.Admin,
                roleSets.Active,
                roleSets.Pending,
                entity.UpdatedAtUtc);
        });
    }

    private static async Task<(HashSet<UuidCiphertextBytes> Admin, HashSet<UuidCiphertextBytes> Active, HashSet<UuidCiphertextBytes> Pending)> LoadRoleSetsAsync(
        PercolatorDbContext dbContext,
        Guid channelIdGuid,
        CancellationToken cancellationToken)
    {
        var rows = await dbContext.RelayLedgerRoleCiphertexts
            .AsNoTracking()
            .Where(r => r.ChannelId == channelIdGuid)
            .ToListAsync(cancellationToken);

        var admin = new HashSet<UuidCiphertextBytes>();
        var active = new HashSet<UuidCiphertextBytes>();
        var pending = new HashSet<UuidCiphertextBytes>();
        foreach (var row in rows)
        {
            var ciphertext = UuidCiphertextBytes.FromSpan(row.UuidCiphertext);
            switch (row.RoleKind)
            {
                case 1: admin.Add(ciphertext); break;
                case 2: active.Add(ciphertext); break;
                default: pending.Add(ciphertext); break;
            }
        }

        return (admin, active, pending);
    }

    public Task<IReadOnlyList<RelayGroupLedger>> GetAllForRelayAsync(Domain.Identities.PublicIdentityId relayIdentityId, CancellationToken cancellationToken = default)
    {
        var relayGuid = relayIdentityId.Value;

        return WithContextAsync<IReadOnlyList<RelayGroupLedger>>(async dbContext =>
        {
            var entities = await dbContext.RelayLedgerEpochs
                .AsNoTracking()
                .Where(l => l.RelayIdentityId == relayGuid)
                .ToListAsync(cancellationToken);

            var result = new List<RelayGroupLedger>(entities.Count);
            foreach (var entity in entities)
            {
                var rosterBlob = EncryptedEntriesBlob.FromSpan(entity.EncryptedRosterBlob);
                var publicParams = ZkGroupPublicParams.FromSpan(entity.ZkPublicParams);
                var roleSets = await LoadRoleSetsAsync(dbContext, entity.ChannelId, cancellationToken);

                result.Add(RelayGroupLedger.Rehydrate(
                    new ChannelId(entity.ChannelId),
                    relayIdentityId,
                    new EpochNumber(entity.CurrentEpoch),
                    rosterBlob,
                    publicParams,
                    roleSets.Admin,
                    roleSets.Active,
                    roleSets.Pending,
                    entity.UpdatedAtUtc));
            }

            return result;
        });
    }

    public Task SaveAsync(RelayGroupLedger ledger, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ledger);

        var channelIdGuid = ledger.ChannelId.Value;
        var relayGuid = ledger.RelayIdentityId.Value;
        var rosterBytes = ledger.EncryptedRosterBlob.Span.ToArray();
        var paramsBytes = ledger.PublicParams.Span.ToArray();
        var now = DateTimeOffset.UtcNow;

        return WithContextAsync(async dbContext =>
        {
            var existing = await dbContext.RelayLedgerEpochs
                .FirstOrDefaultAsync(l => l.ChannelId == channelIdGuid, cancellationToken);

            if (existing == null)
            {
                var entity = new RelayLedgerEpochEntity
                {
                    ChannelId = channelIdGuid,
                    RelayIdentityId = relayGuid,
                    CurrentEpoch = ledger.CurrentEpoch.Value,
                    EncryptedRosterBlob = rosterBytes,
                    ZkPublicParams = paramsBytes,
                    UpdatedAtUtc = now
                };
                await dbContext.RelayLedgerEpochs.AddAsync(entity, cancellationToken);
            }
            else
            {
                existing.RelayIdentityId = relayGuid;
                existing.CurrentEpoch = ledger.CurrentEpoch.Value;
                existing.EncryptedRosterBlob = rosterBytes;
                existing.ZkPublicParams = paramsBytes;
                existing.UpdatedAtUtc = now;
            }

            await PersistRoleSetsAsync(dbContext, channelIdGuid, ledger, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        });
    }

    private static async Task PersistRoleSetsAsync(
        PercolatorDbContext dbContext,
        Guid channelIdGuid,
        RelayGroupLedger ledger,
        CancellationToken cancellationToken)
    {
        var existingRows = await dbContext.RelayLedgerRoleCiphertexts
            .Where(r => r.ChannelId == channelIdGuid)
            .ToListAsync(cancellationToken);

        dbContext.RelayLedgerRoleCiphertexts.RemoveRange(existingRows);

        void AddRows(IReadOnlySet<UuidCiphertextBytes> ciphertexts, int roleKind)
        {
            foreach (var ciphertext in ciphertexts)
            {
                dbContext.RelayLedgerRoleCiphertexts.Add(new RelayLedgerRoleCiphertextEntity
                {
                    ChannelId = channelIdGuid,
                    RoleKind = roleKind,
                    UuidCiphertext = ciphertext.Span.ToArray()
                });
            }
        }

        AddRows(ledger.AdminUuidCiphertexts, 1);
        AddRows(ledger.ActiveUuidCiphertexts, 2);
        AddRows(ledger.PendingUuidCiphertexts, 3);
    }
}
