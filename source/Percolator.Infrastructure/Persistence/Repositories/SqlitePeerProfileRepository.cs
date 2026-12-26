using Percolator.Infrastructure.Serialization;
using Percolator.PluginSdk.Profiles;

// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.PluginSdk;

public sealed class SqlitePeerProfileRepository : IPeerProfileRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlitePeerProfileRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<PeerProfileRecord?> GetByPeerIdAsync(
        Domain.Identities.PublicIdentityId ownerIdentityId,
        Domain.Identities.PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerIdentityId.Value;
        var peerGuid = peerId.Value;

        var entity = await db.PeerProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.OwnerIdentityId == ownerGuid && p.PeerId == peerGuid, ct);

        if (entity == null)
        {
            return null;
        }

        BlobReference? avatarRef = entity.AvatarReferenceBlob is { Length: > 0 }
            ? PeerProfileMetadataStorageSerializer.DeserializeAvatarReference(entity.AvatarReferenceBlob)
            : null;

        return new PeerProfileRecord(
            ownerIdentityId,
            peerId,
            entity.DisplayName,
            entity.StatusBio,
            avatarRef,
            entity.Revision,
            entity.UpdatedAtUtc);
    }

    public async Task<IReadOnlyDictionary<Domain.Identities.PublicIdentityId, PeerProfileRecord>> GetByPeerIdsAsync(
        Domain.Identities.PublicIdentityId ownerIdentityId,
        IReadOnlyCollection<Domain.Identities.PublicIdentityId> peerIds,
        CancellationToken ct = default)
    {
        var result = new Dictionary<Domain.Identities.PublicIdentityId, PeerProfileRecord>();
        if (peerIds.Count == 0)
        {
            return result;
        }

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerIdentityId.Value;
        var peerGuids = peerIds.Select(id => id.Value).Distinct().ToList();

        var entities = await db.PeerProfiles
            .AsNoTracking()
            .Where(p => p.OwnerIdentityId == ownerGuid && peerGuids.Contains(p.PeerId))
            .ToListAsync(ct);

        foreach (var entity in entities)
        {
            BlobReference? avatarRef = entity.AvatarReferenceBlob is { Length: > 0 }
                ? PeerProfileMetadataStorageSerializer.DeserializeAvatarReference(entity.AvatarReferenceBlob)
                : null;

            var peerId = new Domain.Identities.PublicIdentityId(entity.PeerId);
            result[peerId] = new PeerProfileRecord(
                ownerIdentityId,
                peerId,
                entity.DisplayName,
                entity.StatusBio,
                avatarRef,
                entity.Revision,
                entity.UpdatedAtUtc);
        }

        return result;
    }

    public async Task SaveAsync(PeerProfileRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var ownerGuid = record.OwnerIdentityId.Value;
        var peerGuid = record.PeerId.Value;
        var avatarBlob = record.AvatarReference != null
            ? PeerProfileMetadataStorageSerializer.SerializeAvatarReference(record.AvatarReference)
            : null;

        var existing = await db.PeerProfiles
            .FirstOrDefaultAsync(p => p.OwnerIdentityId == ownerGuid && p.PeerId == peerGuid, ct);

        if (existing == null)
        {
            var entity = new PeerProfileEntity
            {
                OwnerIdentityId = ownerGuid,
                PeerId = peerGuid,
                DisplayName = record.DisplayName,
                StatusBio = record.StatusBio,
                AvatarReferenceBlob = avatarBlob,
                Revision = record.Revision,
                UpdatedAtUtc = record.UpdatedAtUtc
            };
            await db.PeerProfiles.AddAsync(entity, ct);
        }
        else
        {
            existing.DisplayName = record.DisplayName;
            existing.StatusBio = record.StatusBio;
            existing.AvatarReferenceBlob = avatarBlob;
            existing.Revision = record.Revision;
            existing.UpdatedAtUtc = record.UpdatedAtUtc;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<PeerProfileSourceSnapshot>> GetSourceSnapshotsAsync(
        Domain.Identities.PublicIdentityId ownerIdentityId,
        Domain.Identities.PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerIdentityId.Value;
        var peerGuid = peerId.Value;

        var entities = await db.PeerProfileSnapshots
            .AsNoTracking()
            .Where(s => s.OwnerIdentityId == ownerGuid && s.PeerId == peerGuid)
            .OrderByDescending(s => s.LastObservedAtUtc)
            .ToListAsync(ct);

        return entities.Select(e =>
        {
            var metadata = PeerProfileMetadataStorageSerializer.DeserializeMetadata(e.MetadataBlob);
            var locator = BlindedProfileLocator.FromSpan(e.BlindedLocator);

            return new PeerProfileSourceSnapshot(
                ownerIdentityId,
                peerId,
                e.SourceEndpoint,
                (ProfileSourceType)e.SourceType,
                metadata,
                locator,
                e.LastObservedAtUtc);
        }).ToList();
    }

    public async Task SaveSourceSnapshotAsync(PeerProfileSourceSnapshot snapshot, int maxSnapshotsPerPeer = 5, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var ownerGuid = snapshot.OwnerIdentityId.Value;
        var peerGuid = snapshot.PeerId.Value;
        var locatorBytes = snapshot.BlindedLocator.Span.ToArray();
        var metaBlob = PeerProfileMetadataStorageSerializer.SerializeMetadata(snapshot.Metadata);

        var existing = await db.PeerProfileSnapshots
            .FirstOrDefaultAsync(s => s.OwnerIdentityId == ownerGuid && s.PeerId == peerGuid && s.SourceEndpoint == snapshot.SourceEndpoint, ct);

        if (existing == null)
        {
            var entity = new PeerProfileSnapshotEntity
            {
                OwnerIdentityId = ownerGuid,
                PeerId = peerGuid,
                SourceEndpoint = snapshot.SourceEndpoint,
                SourceType = (int)snapshot.SourceType,
                BlindedLocator = locatorBytes,
                MetadataBlob = metaBlob,
                LastObservedAtUtc = snapshot.LastObservedAtUtc
            };
            await db.PeerProfileSnapshots.AddAsync(entity, ct);
        }
        else
        {
            existing.SourceType = (int)snapshot.SourceType;
            existing.BlindedLocator = locatorBytes;
            existing.MetadataBlob = metaBlob;
            existing.LastObservedAtUtc = snapshot.LastObservedAtUtc;
        }

        // Bounded retention per owner + peer
        var peerSnapshots = await db.PeerProfileSnapshots
            .Where(s => s.OwnerIdentityId == ownerGuid && s.PeerId == peerGuid)
            .OrderByDescending(s => s.LastObservedAtUtc)
            .ToListAsync(ct);

        if (peerSnapshots.Count > maxSnapshotsPerPeer)
        {
            var toRemove = peerSnapshots.Skip(maxSnapshotsPerPeer);
            db.PeerProfileSnapshots.RemoveRange(toRemove);
        }

        await db.SaveChangesAsync(ct);
    }
}
