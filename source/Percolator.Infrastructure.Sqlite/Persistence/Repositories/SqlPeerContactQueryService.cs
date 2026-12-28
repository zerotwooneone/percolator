using Percolator.Application.Ports;

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security;

public sealed class SqlPeerContactQueryService : IPeerContactQueryService
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbFactory;
    private readonly Microsoft.Extensions.Logging.ILogger<SqlPeerContactQueryService> _logger;

    public SqlPeerContactQueryService(
        IDbContextFactory<PercolatorDbContext> dbFactory,
        Microsoft.Extensions.Logging.ILogger<SqlPeerContactQueryService> logger)
    {
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private async Task<TResult> WithContextAsync<TResult>(Func<PercolatorDbContext, Task<TResult>> query)
    {
        await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await query(db).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<PeerContactSummaryReadModel>> GetContactSummariesAsync(Domain.Identities.PublicIdentityId ownerId, CancellationToken ct = default)
    {
        return WithContextAsync(async db =>
        {
            var ownerGuid = ownerId.Value;

            var contacts = await db.PeerContacts
                .AsNoTracking()
                .Where(c => c.OwnerIdentityId == ownerGuid)
                .OrderBy(c => c.Nickname)
                .Select(c => new
                {
                    c.RemotePeerId,
                    c.Nickname,
                    c.TrustLevel,
                    c.State,
                    c.CreatedAtUtc,
                    c.LastSeenAtUtc
                })
                .ToListAsync(ct).ConfigureAwait(false);

            var now = DateTimeOffset.UtcNow;
            return (IReadOnlyList<PeerContactSummaryReadModel>)contacts.Select(c =>
            {
                var isOnline = c.LastSeenAtUtc.HasValue && (now - c.LastSeenAtUtc.Value).TotalMinutes < 5;
                return new PeerContactSummaryReadModel(
                    new Domain.Identities.PublicIdentityId(c.RemotePeerId),
                    c.Nickname,
                    (PeerTrustLevel)c.TrustLevel,
                    (ContactState)c.State,
                    c.CreatedAtUtc,
                    isOnline);
            }).ToList();
        });
    }

    public Task<PeerContactDetailReadModel?> GetContactDetailAsync(Domain.Identities.PublicIdentityId ownerId, Domain.Identities.PublicIdentityId contactId, CancellationToken ct = default)
    {
        return WithContextAsync(async db =>
        {
            var ownerGuid = ownerId.Value;
            var contactGuid = contactId.Value;

            var entity = await db.PeerContacts
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.OwnerIdentityId == ownerGuid && c.RemotePeerId == contactGuid, ct).ConfigureAwait(false);

            if (entity == null)
            {
                return null;
            }

            var devices = await db.PeerContactDevices
                .AsNoTracking()
                .Where(d => d.OwnerIdentityId == ownerGuid && d.RemotePeerId == contactGuid)
                .Select(d => new DeviceId(d.DeviceId))
                .ToListAsync(ct).ConfigureAwait(false);

            var primaryKey = entity.PrimaryPublicKey != null && entity.PrimaryPublicKey.Length == 32
                ? IdentityKey.FromSpan(entity.PrimaryPublicKey)
                : IdentityKey.FromSpan(new byte[32]);

            return new PeerContactDetailReadModel(
                contactId,
                entity.Nickname,
                (PeerTrustLevel)entity.TrustLevel,
                (ContactState)entity.State,
                primaryKey,
                devices,
                entity.CreatedAtUtc,
                entity.LastSeenAtUtc ?? entity.CreatedAtUtc);
        });
    }

    public Task<PeerVerificationReadModel> GetPeerVerificationAsync(
        Domain.Identities.PublicIdentityId ownerId, Domain.Identities.PublicIdentityId peerId, CancellationToken ct = default)
    {
        return WithContextAsync(async db =>
        {
            var ownerGuid = ownerId.Value;
            var peerGuid = peerId.Value;

            var ownerKeyEntity = await db.VaultIdentityKeys
                .AsNoTracking()
                .FirstOrDefaultAsync(k => k.Id == ownerGuid, ct).ConfigureAwait(false);
            var pinEntity = await db.PeerIdentityKeyPins
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.OwnerIdentityId == ownerGuid && p.PeerIdentityId == peerGuid, ct)
                .ConfigureAwait(false);

            // Surface corruption instead of masquerading as "unpinned": a pin row whose
            // key is not a 32-byte public key, or whose status int does not map to a known
            // IdentityVerificationStatus, is malformed — log + flag, never silently default.
            var pinMalformed = false;
            IdentityKey? pinnedKey = null;
            if (pinEntity?.IdentityPublicKey is { } keyBytes)
            {
                if (keyBytes.Length == 32)
                {
                    pinnedKey = IdentityKey.FromSpan(keyBytes);
                }
                else
                {
                    pinMalformed = true;
                    _logger.LogWarning(
                        "Peer identity key pin for {PeerId} under {OwnerId} has a malformed {KeyLength}-byte public key — treating as corrupt",
                        peerId.Value, ownerId.Value, keyBytes.Length);
                }
            }

            var status = IdentityVerificationStatus.Default;
            if (pinEntity is not null)
            {
                if (Enum.IsDefined((IdentityVerificationStatus)pinEntity.VerificationStatus))
                {
                    status = (IdentityVerificationStatus)pinEntity.VerificationStatus;
                }
                else
                {
                    pinMalformed = true;
                    _logger.LogWarning(
                        "Peer identity key pin for {PeerId} under {OwnerId} has unknown VerificationStatus {Status} — treating as corrupt",
                        peerId.Value, ownerId.Value, pinEntity.VerificationStatus);
                }
            }

            SafetyNumber? safetyNumber = null;
            if (ownerKeyEntity?.PublicKey is { Length: 32 } ownerKeyBytes && pinnedKey is not null)
            {
                safetyNumber = SafetyNumberGenerator.Compute60DigitFingerprint(
                    ownerId, IdentityKey.FromSpan(ownerKeyBytes), peerId, pinnedKey);
            }

            return new PeerVerificationReadModel(
                peerId,
                pinnedKey,
                status,
                pinMalformed || (pinEntity?.NeedsApproval ?? false),
                pinEntity?.VerifiedAtUtc,
                safetyNumber,
                pinMalformed);
        });
    }
}
