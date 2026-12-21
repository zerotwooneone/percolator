using Percolator.PluginSdk.Profiles;

// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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

        BlobReference? avatarRef = !string.IsNullOrEmpty(entity.AvatarReferenceJson)
            ? JsonSerializer.Deserialize<BlobReference>(entity.AvatarReferenceJson)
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

    public async Task SaveAsync(PeerProfileRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var ownerGuid = record.OwnerIdentityId.Value;
        var peerGuid = record.PeerId.Value;
        var avatarJson = record.AvatarReference != null ? JsonSerializer.Serialize(record.AvatarReference) : null;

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
                AvatarReferenceJson = avatarJson,
                Revision = record.Revision,
                UpdatedAtUtc = record.UpdatedAtUtc
            };
            await db.PeerProfiles.AddAsync(entity, ct);
        }
        else
        {
            existing.DisplayName = record.DisplayName;
            existing.StatusBio = record.StatusBio;
            existing.AvatarReferenceJson = avatarJson;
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
            var metadata = DeserializeMetadata(e.MetadataJson);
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
        var metaJson = SerializeMetadata(snapshot.Metadata);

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
                MetadataJson = metaJson,
                LastObservedAtUtc = snapshot.LastObservedAtUtc
            };
            await db.PeerProfileSnapshots.AddAsync(entity, ct);
        }
        else
        {
            existing.SourceType = (int)snapshot.SourceType;
            existing.BlindedLocator = locatorBytes;
            existing.MetadataJson = metaJson;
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

    private static string SerializeMetadata(ProfileMetadata meta)
    {
        var dto = new MetadataDto
        {
            DisplayName = meta.DisplayName,
            StatusBio = meta.StatusBio,
            Revision = meta.Revision,
            AvatarBytesBase64 = meta.AvatarBytes != null ? Convert.ToBase64String(meta.AvatarBytes) : null,
            AvatarReferenceJson = meta.AvatarReference != null ? JsonSerializer.Serialize(meta.AvatarReference) : null
        };
        return JsonSerializer.Serialize(dto);
    }

    private static ProfileMetadata DeserializeMetadata(string json)
    {
        if (string.IsNullOrEmpty(json)) return new ProfileMetadata(string.Empty, null, null, 0);

        try
        {
            var dto = JsonSerializer.Deserialize<MetadataDto>(json);
            if (dto == null) return new ProfileMetadata(string.Empty, null, null, 0);

            var avatarBytes = !string.IsNullOrEmpty(dto.AvatarBytesBase64)
                ? Convert.FromBase64String(dto.AvatarBytesBase64)
                : null;

            BlobReference? avatarRef = !string.IsNullOrEmpty(dto.AvatarReferenceJson)
                ? JsonSerializer.Deserialize<BlobReference>(dto.AvatarReferenceJson)
                : null;

            return new ProfileMetadata(
                dto.DisplayName ?? string.Empty,
                avatarBytes,
                dto.StatusBio,
                dto.Revision,
                avatarRef);
        }
        catch
        {
            return new ProfileMetadata(string.Empty, null, null, 0);
        }
    }

    private sealed class MetadataDto
    {
        public string? DisplayName { get; set; }
        public string? StatusBio { get; set; }
        public uint Revision { get; set; }
        public string? AvatarBytesBase64 { get; set; }
        public string? AvatarReferenceJson { get; set; }
    }
}
