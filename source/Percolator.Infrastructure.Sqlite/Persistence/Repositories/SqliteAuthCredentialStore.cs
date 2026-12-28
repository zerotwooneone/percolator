// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Application.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// SQLite-backed cache of received zkgroup <c>AuthCredentialWithPni</c> credentials, keyed by
/// the relay's cryptographic <see cref="PublicIdentityId"/>, owner identity, and UTC-midnight
/// redemption time — credentials survive mutable relay endpoint (host/port) edits.
/// </summary>
public sealed class SqliteAuthCredentialStore : IAuthCredentialStore
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqliteAuthCredentialStore(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<CachedAuthCredential?> GetAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        ulong redemptionTimeEpochSeconds,
        CancellationToken ct = default)
    {
        if (!relayIdentityId.IsValid)
        {
            throw new ArgumentException("Relay identity ID must be valid.", nameof(relayIdentityId));
        }

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var relayGuid = relayIdentityId.Value;
        var ownerGuid = ownerIdentityId.Value;
        var redemption = checked((long)redemptionTimeEpochSeconds);

        var entity = await db.VaultAuthCredentials
            .AsNoTracking()
            .FirstOrDefaultAsync(
                c => c.RelayIdentityId == relayGuid && c.OwnerIdentityId == ownerGuid && c.RedemptionTimeEpochSeconds == redemption,
                ct)
            .ConfigureAwait(false);

        if (entity == null)
        {
            return null;
        }

        return new CachedAuthCredential(
            ServerPublicParamsBytes.FromSpan(entity.ServerPublicParams),
            AuthCredentialBytes.FromSpan(entity.Credential),
            redemptionTimeEpochSeconds);
    }

    public async Task SaveAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        CachedAuthCredential credential,
        CancellationToken ct = default)
    {
        if (!relayIdentityId.IsValid)
        {
            throw new ArgumentException("Relay identity ID must be valid.", nameof(relayIdentityId));
        }

        ArgumentNullException.ThrowIfNull(credential);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var relayGuid = relayIdentityId.Value;
        var ownerGuid = ownerIdentityId.Value;
        var redemption = checked((long)credential.RedemptionTimeEpochSeconds);

        var existing = await db.VaultAuthCredentials
            .FirstOrDefaultAsync(
                c => c.RelayIdentityId == relayGuid && c.OwnerIdentityId == ownerGuid && c.RedemptionTimeEpochSeconds == redemption,
                ct)
            .ConfigureAwait(false);

        if (existing == null)
        {
            await db.VaultAuthCredentials.AddAsync(new VaultAuthCredentialEntity
            {
                RelayIdentityId = relayGuid,
                OwnerIdentityId = ownerGuid,
                RedemptionTimeEpochSeconds = redemption,
                ServerPublicParams = credential.ServerPublicParams.Span.ToArray(),
                Credential = credential.Credential.Span.ToArray(),
                CreatedAtUtc = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
        }
        else
        {
            existing.ServerPublicParams = credential.ServerPublicParams.Span.ToArray();
            existing.Credential = credential.Credential.Span.ToArray();
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
