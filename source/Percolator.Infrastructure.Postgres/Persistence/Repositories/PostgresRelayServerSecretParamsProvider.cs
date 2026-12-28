namespace Percolator.Infrastructure.Postgres.Persistence.Repositories;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Postgres.Persistence.Entities;
using Percolator.Infrastructure.Security;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Relay-host service providing the persisted zkgroup <c>ServerSecretParams</c> for the
/// hosted relay identity. Generated exactly once on first use; never leaves the relay
/// host process. Unlike the SQLite vault, the Postgres row is not encrypted at rest —
/// deployment must supply disk/TDE encryption (§3.2 of postgres-sql.md).
/// </summary>
public sealed class PostgresRelayServerSecretParamsProvider : IRelayServerSecretParamsProvider
{
    private readonly SemaphoreSlim _generationGate = new(1, 1);
    private readonly IDbContextFactory<PercolatorRelayDbContext> _contextFactory;
    private readonly ZkgroupCryptographyService _zkgroupCrypto;

    public PostgresRelayServerSecretParamsProvider(
        IDbContextFactory<PercolatorRelayDbContext> contextFactory,
        ZkgroupCryptographyService zkgroupCrypto)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _zkgroupCrypto = zkgroupCrypto ?? throw new ArgumentNullException(nameof(zkgroupCrypto));
    }

    public async Task<ServerSecretParamsBytes> GetOrCreateAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        var relayGuid = relayIdentityId.Value;

        await using (var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            var existing = await db.RelayServerSecretParams
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.RelayIdentityId == relayGuid, ct)
                .ConfigureAwait(false);

            if (existing != null)
            {
                return ServerSecretParamsBytes.FromSpan(existing.SecretParams);
            }
        }

        // Serialize generation: concurrent first-use must not mint divergent server params,
        // or presentations verified under one secret would fail against the other.
        await _generationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var recheck = await db.RelayServerSecretParams
                .FirstOrDefaultAsync(r => r.RelayIdentityId == relayGuid, ct)
                .ConfigureAwait(false);

            if (recheck != null)
            {
                return ServerSecretParamsBytes.FromSpan(recheck.SecretParams);
            }

            var generated = _zkgroupCrypto.GenerateServerSecretParams();
            var bytes = generated.Span.ToArray();

            await db.RelayServerSecretParams.AddAsync(new RelayServerSecretParamsEntity
            {
                RelayIdentityId = relayGuid,
                SecretParams = bytes,
                CreatedAtUtc = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);

            try
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // Cross-instance first-use race — the gate only serializes this process.
                // A committed row under the same relay identity means another host won;
                // return the persisted winner rather than a divergent generated value.
                await using var verify = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                var winner = await verify.RelayServerSecretParams
                    .AsNoTracking()
                    .FirstOrDefaultAsync(r => r.RelayIdentityId == relayGuid, ct)
                    .ConfigureAwait(false);

                if (winner is null)
                {
                    throw;
                }

                return ServerSecretParamsBytes.FromSpan(winner.SecretParams);
            }

            return generated;
        }
        finally
        {
            _generationGate.Release();
        }
    }
}
