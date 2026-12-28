namespace Percolator.Infrastructure.Postgres.Persistence.Repositories;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Postgres.Persistence.Entities;

public sealed class PostgresRelayPreKeyRepository : IRelayPreKeyRepository
{
    private readonly IDbContextFactory<PercolatorRelayDbContext> _contextFactory;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public PostgresRelayPreKeyRepository(IDbContextFactory<PercolatorRelayDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    private SemaphoreSlim GetLock(byte[] routingBytes, uint deviceId)
    {
        string key = $"{Convert.ToHexString(routingBytes)}:{deviceId}";
        return _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
    }

    private async Task<TResult> WithContextAsync<TResult>(Func<PercolatorRelayDbContext, Task<TResult>> action)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await action(context).ConfigureAwait(false);
    }

    public Task<RelayHostedPreKeyBundle?> GetAsync(RelayDeviceAccountId account, CancellationToken cancellationToken = default)
    {
        var routingBytes = account.OwnerIdentityId.ToByteArray();
        var deviceId = account.DeviceId;

        return WithContextAsync(async dbContext =>
        {
            var entity = await dbContext.RelayPreKeys
                .AsNoTracking()
                .FirstOrDefaultAsync(k => k.RoutingToken == routingBytes && k.DeviceId == deviceId.Value, cancellationToken);

            if (entity == null) return null;

            var opkEntities = await dbContext.RelayOneTimePreKeys
                .AsNoTracking()
                .Where(k => k.OwnerRoutingToken == routingBytes && k.DeviceId == deviceId.Value)
                .OrderBy(k => k.PreKeyId)
                .ToListAsync(cancellationToken);

            var pqOpkEntities = await dbContext.RelayPqOneTimePreKeys
                .AsNoTracking()
                .Where(k => k.OwnerRoutingToken == routingBytes && k.DeviceId == deviceId.Value)
                .OrderBy(k => k.PreKeyId)
                .ToListAsync(cancellationToken);

            var opks = opkEntities.Select(o => (o.PreKeyId, DhPublicKey.FromSpan(o.PublicKey))).ToList();
            var pqOpks = pqOpkEntities.Select(MapPqOpk).ToList();
            return MapEntityToDomain(entity, opks, pqOpks);
        });
    }

    public Task<IReadOnlyList<RelayHostedPreKeyBundle>> GetAllForAccountAsync(PublicIdentityId ownerIdentityId, CancellationToken cancellationToken = default)
    {
        var routingBytes = ownerIdentityId.ToByteArray();

        return WithContextAsync<IReadOnlyList<RelayHostedPreKeyBundle>>(async dbContext =>
        {
            var entities = await dbContext.RelayPreKeys
                .AsNoTracking()
                .Where(k => k.RoutingToken == routingBytes)
                .ToListAsync(cancellationToken);

            var allOpks = await dbContext.RelayOneTimePreKeys
                .AsNoTracking()
                .Where(k => k.OwnerRoutingToken == routingBytes)
                .OrderBy(k => k.PreKeyId)
                .ToListAsync(cancellationToken);

            var opksByDevice = allOpks.GroupBy(o => o.DeviceId).ToDictionary(g => g.Key, g => g.ToList());

            var allPqOpks = await dbContext.RelayPqOneTimePreKeys
                .AsNoTracking()
                .Where(k => k.OwnerRoutingToken == routingBytes)
                .OrderBy(k => k.PreKeyId)
                .ToListAsync(cancellationToken);

            var pqOpksByDevice = allPqOpks.GroupBy(o => o.DeviceId).ToDictionary(g => g.Key, g => g.ToList());

            var result = new List<RelayHostedPreKeyBundle>(entities.Count);
            foreach (var entity in entities)
            {
                var opkList = opksByDevice.TryGetValue(entity.DeviceId, out var list)
                    ? list.Select(o => (o.PreKeyId, DhPublicKey.FromSpan(o.PublicKey))).ToList()
                    : new List<(uint, DhPublicKey)>();
                var pqOpkList = pqOpksByDevice.TryGetValue(entity.DeviceId, out var pqList)
                    ? pqList.Select(MapPqOpk).ToList()
                    : new List<HostedPqOneTimePreKey>();
                result.Add(MapEntityToDomain(entity, opkList, pqOpkList));
            }

            return result;
        });
    }

    public Task<bool> HasActivePreKeyAsync(RelayDeviceAccountId account, CancellationToken cancellationToken = default)
    {
        var routingBytes = account.OwnerIdentityId.ToByteArray();
        return WithContextAsync(async dbContext =>
        {
            return await dbContext.RelayPreKeys
                .AsNoTracking()
                .AnyAsync(k => k.RoutingToken == routingBytes && k.DeviceId == account.DeviceId.Value, cancellationToken);
        });
    }

    public async Task SaveAsync(RelayHostedPreKeyBundle bundle, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);

        var routingBytes = bundle.Account.OwnerIdentityId.ToByteArray();
        var idKeyBytes = bundle.IdentityKey.Span.ToArray();
        var signedKeyBytes = bundle.SignedPreKey.Span.ToArray();
        var sigBytes = bundle.SignedPreKeySignature.Span.ToArray();
        var now = DateTimeOffset.UtcNow;
        var sem = GetLock(routingBytes, bundle.DeviceId.Value);

        await sem.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var dbContext = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var existing = await dbContext.RelayPreKeys
                .FirstOrDefaultAsync(k => k.RoutingToken == routingBytes && k.DeviceId == bundle.DeviceId.Value, cancellationToken);

            var pqPubBytes = bundle.PqLastResortPreKey.PublicKey.Span.ToArray();
            var pqSigBytes = bundle.PqLastResortPreKey.Signature.Span.ToArray();

            if (existing == null)
            {
                var entity = new RelayPreKeyEntity
                {
                    RoutingToken = routingBytes,
                    DeviceId = bundle.DeviceId.Value,
                    RegistrationId = bundle.RegistrationId.Value,
                    IdentityKey = idKeyBytes,
                    SignedPreKey = signedKeyBytes,
                    SignedPreKeySignature = sigBytes,
                    SignedPreKeyId = bundle.SignedPreKeyId.Value,
                    PqLastResortKeyId = bundle.PqLastResortPreKey.KeyId.Value,
                    PqLastResortPublicKey = pqPubBytes,
                    PqLastResortSignature = pqSigBytes,
                    UpdatedAtUtc = now
                };
                await dbContext.RelayPreKeys.AddAsync(entity, cancellationToken);
            }
            else
            {
                existing.RegistrationId = bundle.RegistrationId.Value;
                existing.IdentityKey = idKeyBytes;
                existing.SignedPreKey = signedKeyBytes;
                existing.SignedPreKeySignature = sigBytes;
                existing.SignedPreKeyId = bundle.SignedPreKeyId.Value;
                existing.PqLastResortKeyId = bundle.PqLastResortPreKey.KeyId.Value;
                existing.PqLastResortPublicKey = pqPubBytes;
                existing.PqLastResortSignature = pqSigBytes;
                existing.UpdatedAtUtc = now;
            }

            var existingOpks = await dbContext.RelayOneTimePreKeys
                .Where(k => k.OwnerRoutingToken == routingBytes && k.DeviceId == bundle.DeviceId.Value)
                .ToListAsync(cancellationToken);

            var currentKeyIds = bundle.OneTimePreKeys.Select(k => k.KeyId).ToHashSet();
            var toRemove = existingOpks.Where(k => !currentKeyIds.Contains(k.PreKeyId)).ToList();
            if (toRemove.Count > 0)
            {
                dbContext.RelayOneTimePreKeys.RemoveRange(toRemove);
            }

            var existingKeyIds = existingOpks.Select(k => k.PreKeyId).ToHashSet();
            var newOpks = bundle.OneTimePreKeys
                .Where(k => !existingKeyIds.Contains(k.KeyId))
                .Select(k => new RelayOneTimePreKeyEntity
                {
                    OwnerRoutingToken = routingBytes,
                    DeviceId = bundle.DeviceId.Value,
                    PreKeyId = k.KeyId,
                    PublicKey = k.Key.Span.ToArray()
                });

            await dbContext.RelayOneTimePreKeys.AddRangeAsync(newOpks, cancellationToken);

            // Mirror the PQOPK pool the same way: drop rows no longer hosted, add new key ids.
            var existingPqOpks = await dbContext.RelayPqOneTimePreKeys
                .Where(k => k.OwnerRoutingToken == routingBytes && k.DeviceId == bundle.DeviceId.Value)
                .ToListAsync(cancellationToken);

            var currentPqKeyIds = bundle.PqOneTimePreKeys.Select(k => k.KeyId.Value).ToHashSet();
            var pqToRemove = existingPqOpks.Where(k => !currentPqKeyIds.Contains(k.PreKeyId)).ToList();
            if (pqToRemove.Count > 0)
            {
                dbContext.RelayPqOneTimePreKeys.RemoveRange(pqToRemove);
            }

            var existingPqKeyIds = existingPqOpks.Select(k => k.PreKeyId).ToHashSet();
            var newPqOpks = bundle.PqOneTimePreKeys
                .Where(k => !existingPqKeyIds.Contains(k.KeyId.Value))
                .Select(k => new RelayPqOneTimePreKeyEntity
                {
                    OwnerRoutingToken = routingBytes,
                    DeviceId = bundle.DeviceId.Value,
                    PreKeyId = k.KeyId.Value,
                    PublicKey = k.PublicKey.Span.ToArray(),
                    Signature = k.Signature.Span.ToArray()
                });

            await dbContext.RelayPqOneTimePreKeys.AddRangeAsync(newPqOpks, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            sem.Release();
        }
    }

    public async Task DeleteAsync(RelayDeviceAccountId account, CancellationToken cancellationToken = default)
    {
        var routingBytes = account.OwnerIdentityId.ToByteArray();
        var deviceId = account.DeviceId;
        var sem = GetLock(routingBytes, deviceId.Value);

        await sem.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var dbContext = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var existing = await dbContext.RelayPreKeys
                .FirstOrDefaultAsync(k => k.RoutingToken == routingBytes && k.DeviceId == deviceId.Value, cancellationToken);

            if (existing != null)
            {
                dbContext.RelayPreKeys.Remove(existing);
            }

            var opks = await dbContext.RelayOneTimePreKeys
                .Where(k => k.OwnerRoutingToken == routingBytes && k.DeviceId == deviceId.Value)
                .ToListAsync(cancellationToken);

            if (opks.Count > 0)
            {
                dbContext.RelayOneTimePreKeys.RemoveRange(opks);
            }

            var pqOpks = await dbContext.RelayPqOneTimePreKeys
                .Where(k => k.OwnerRoutingToken == routingBytes && k.DeviceId == deviceId.Value)
                .ToListAsync(cancellationToken);

            if (pqOpks.Count > 0)
            {
                dbContext.RelayPqOneTimePreKeys.RemoveRange(pqOpks);
            }

            await dbContext.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            sem.Release();
        }
    }

    public async Task<PreKeyBundle?> ConsumePreKeyBundleAsync(RelayDeviceAccountId account, CancellationToken cancellationToken = default)
    {
        var routingBytes = account.OwnerIdentityId.ToByteArray();
        var deviceId = account.DeviceId;
        var sem = GetLock(routingBytes, deviceId.Value);

        await sem.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var dbContext = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var bundleHeader = await dbContext.RelayPreKeys
                .AsNoTracking()
                .FirstOrDefaultAsync(k => k.RoutingToken == routingBytes && k.DeviceId == deviceId.Value, cancellationToken);

            if (bundleHeader == null)
            {
                return null;
            }

            if (bundleHeader.PqLastResortPublicKey.Length != 1569 || bundleHeader.PqLastResortSignature.Length != 64)
            {
                // Incomplete bundle (no valid PQ last-resort material) — treat as absent so
                // the publisher re-seeds a complete PQXDH bundle rather than serving classical-only keys.
                return null;
            }

            // Atomic single-use dispense: DELETE ... RETURNING with FOR UPDATE SKIP LOCKED
            // in the candidate subquery — concurrent consumers (in- or cross-process) can
            // never receive the same OPK row; a locked lowest-key is skipped, not awaited.
            await using var tx = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var opk = await DispenseOneTimePreKeyAsync(dbContext, routingBytes, deviceId.Value, pq: false, cancellationToken).ConfigureAwait(false);
            var pqOpk = await DispenseOneTimePreKeyAsync(dbContext, routingBytes, deviceId.Value, pq: true, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            var idKey = IdentityKey.FromSpan(bundleHeader.IdentityKey);
            var signedPreKey = DhPublicKey.FromSpan(bundleHeader.SignedPreKey);
            var signedPreKeySig = DeviceLinkProof.FromSpan(bundleHeader.SignedPreKeySignature);
            var signedPreKeyId = new SignedPreKeyId(bundleHeader.SignedPreKeyId == 0 ? 1u : bundleHeader.SignedPreKeyId);
            var otpkKey = opk != null ? DhPublicKey.FromSpan(opk.PublicKey) : null;
            uint otpkId = opk?.PreKeyId ?? 0;

            // PQOPK first; when the pool is exhausted, the last-resort PQSPK is dispensed
            // without deletion — it remains available for subsequent handshakes.
            var pqKeyId = pqOpk?.PreKeyId ?? bundleHeader.PqLastResortKeyId;
            var pqPublic = pqOpk?.PublicKey ?? bundleHeader.PqLastResortPublicKey;
            var pqSig = pqOpk?.Signature ?? bundleHeader.PqLastResortSignature;

            return new PreKeyBundle(
                deviceId,
                new RegistrationId(bundleHeader.RegistrationId),
                idKey,
                signedPreKey,
                signedPreKeySig,
                signedPreKeyId,
                new PqPreKeyId(pqKeyId),
                PqPreKeyPublicBytes.FromSpan(pqPublic),
                DeviceLinkProof.FromSpan(pqSig),
                otpkKey,
                otpkId);
        }
        finally
        {
            sem.Release();
        }
    }

    /// <summary>Dispensed one-time pre-key row — signature present only for the PQ table.</summary>
    private sealed record DispensedOpkRow(uint PreKeyId, byte[] PublicKey, byte[]? Signature);

    /// <summary>
    /// Atomically deletes and returns the lowest-id one-time pre-key row for the account —
    /// <c>FOR UPDATE SKIP LOCKED</c> in the candidate subquery so a concurrently locked
    /// candidate is skipped rather than awaited. Runs inside the caller's transaction.
    /// </summary>
    private static async Task<DispensedOpkRow?> DispenseOneTimePreKeyAsync(
        PercolatorRelayDbContext db,
        byte[] routingBytes,
        uint deviceId,
        bool pq,
        CancellationToken ct)
    {
        var table = pq ? "relay_pq_onetime_prekeys" : "relay_onetime_prekeys";
        var connection = db.Database.GetDbConnection();
        var efTx = db.Database.CurrentTransaction;
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }

        await using var cmd = connection.CreateCommand();
        cmd.Transaction = efTx?.GetDbTransaction();
        cmd.CommandText = $"""
            DELETE FROM {table}
            WHERE ctid = (
                SELECT ctid FROM {table}
                WHERE owner_routing_token = @token AND device_id = @device
                ORDER BY pre_key_id
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            RETURNING owner_routing_token, device_id, pre_key_id, public_key{(pq ? ", signature" : "")}
            """;

        var tokenParam = cmd.CreateParameter();
        tokenParam.ParameterName = "token";
        tokenParam.Value = routingBytes;
        cmd.Parameters.Add(tokenParam);
        var deviceParam = cmd.CreateParameter();
        deviceParam.ParameterName = "device";
        deviceParam.Value = (long)deviceId;
        cmd.Parameters.Add(deviceParam);

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new DispensedOpkRow(
            (uint)(long)reader["pre_key_id"],
            (byte[])reader["public_key"],
            pq ? (byte[])reader["signature"] : null);
    }

    public Task<bool> IsIdentityKeyHostedAsync(IdentityKey identityKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identityKey);
        var keyBytes = identityKey.Span.ToArray();
        return WithContextAsync(dbContext =>
            dbContext.RelayPreKeys
                .AsNoTracking()
                .AnyAsync(k => k.IdentityKey == keyBytes, cancellationToken));
    }

    public async Task<int> PruneExpiredAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
    {
        int totalPurged = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var dbContext = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var stale = await dbContext.RelayPreKeys
                .Where(k => k.UpdatedAtUtc <= cutoffUtc)
                .OrderBy(k => k.UpdatedAtUtc)
                .Select(k => new { k.RoutingToken, k.DeviceId })
                .Take(500)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (stale.Count == 0)
            {
                break;
            }

            var stubs = stale.Select(k => new RelayPreKeyEntity { RoutingToken = k.RoutingToken, DeviceId = k.DeviceId });
            dbContext.RelayPreKeys.RemoveRange(stubs);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            totalPurged += stale.Count;

            if (stale.Count < 500)
            {
                break;
            }
        }

        return totalPurged;
    }

    private static HostedPqOneTimePreKey MapPqOpk(RelayPqOneTimePreKeyEntity entity) =>
        new(
            new PqPreKeyId(entity.PreKeyId),
            PqPreKeyPublicBytes.FromSpan(entity.PublicKey),
            DeviceLinkProof.FromSpan(entity.Signature));

    private static RelayHostedPreKeyBundle MapEntityToDomain(
        RelayPreKeyEntity entity,
        IEnumerable<(uint KeyId, DhPublicKey Key)> opks,
        IEnumerable<HostedPqOneTimePreKey> pqOpks)
    {
        var ownerIdentityId = PublicIdentityId.FromBytes(entity.RoutingToken);
        var deviceId = new DeviceId(entity.DeviceId);
        var account = new RelayDeviceAccountId(ownerIdentityId, deviceId);
        var idKey = IdentityKey.FromSpan(entity.IdentityKey);
        var signedKey = DhPublicKey.FromSpan(entity.SignedPreKey);
        var sig = DeviceLinkProof.FromSpan(entity.SignedPreKeySignature);

        var pqLastResort = new HostedPqOneTimePreKey(
            new PqPreKeyId(entity.PqLastResortKeyId),
            PqPreKeyPublicBytes.FromSpan(entity.PqLastResortPublicKey),
            DeviceLinkProof.FromSpan(entity.PqLastResortSignature));

        return RelayHostedPreKeyBundle.Rehydrate(
            account,
            new RegistrationId(entity.RegistrationId),
            idKey,
            signedKey,
            sig,
            new SignedPreKeyId(entity.SignedPreKeyId == 0 ? 1u : entity.SignedPreKeyId),
            pqLastResort,
            opks,
            pqOpks);
    }
}
