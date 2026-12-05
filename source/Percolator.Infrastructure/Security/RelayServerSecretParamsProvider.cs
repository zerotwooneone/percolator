namespace Percolator.Infrastructure.Security;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Entities;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Relay-host port for the persisted zkgroup <c>ServerSecretParams</c> of the hosted relay
/// identity. Implemented by the SQLite-backed provider in production; test doubles may return
/// canned parameters.
/// </summary>
public interface IRelayServerSecretParamsProvider
{
    Task<ServerSecretParamsBytes> GetOrCreateAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);
}

/// <summary>
/// Relay-host service providing the persisted zkgroup <c>ServerSecretParams</c> for the hosted
/// relay identity. Generated exactly once on first use and persisted in the encrypted vault;
/// never leaves the relay host process.
/// </summary>
public sealed class RelayServerSecretParamsProvider : IRelayServerSecretParamsProvider
{
    private readonly SemaphoreSlim _generationGate = new(1, 1);
    private readonly IDbContextFactory<PercolatorDbContext> _contextFactory;
    private readonly ZkgroupCryptographyService _zkgroupCrypto;

    public RelayServerSecretParamsProvider(
        IDbContextFactory<PercolatorDbContext> contextFactory,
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
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            return generated;
        }
        finally
        {
            _generationGate.Release();
        }
    }
}
