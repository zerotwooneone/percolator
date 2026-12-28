// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Serialization;

public sealed class SqlPeerIntroductionConsentRepository : IPeerIntroductionConsentRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlPeerIntroductionConsentRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task AddAsync(PeerIntroductionConsent consent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(consent);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        byte[]? invitationData = consent.Invitation != null
            ? PeerInvitationStorageSerializer.Serialize(consent.Invitation)
            : null;

        var entity = new PeerIntroductionConsentEntity
        {
            RequestId = consent.RequestId.Value,
            ChannelId = consent.ChannelId.Value,
            LocalIdentityId = consent.LocalIdentityId.ToByteArray(),
            RemotePeerId = consent.RemotePeerId.ToByteArray(),
            CandidatePeerId = consent.CandidatePeerId.ToByteArray(),
            CandidateDisplayName = consent.CandidateDisplayName,
            Note = consent.Note,
            Direction = (byte)consent.Direction,
            Status = (byte)consent.Status,
            ForwardChannelId = consent.ForwardChannelId?.Value,
            InvitationData = invitationData,
            DeclineReason = consent.DeclineReason,
            CreatedAtUnixMs = (ulong)consent.CreatedAtUtc.ToUnixTimeMilliseconds(),
            RespondedAtUnixMs = (ulong?)consent.RespondedAtUtc?.ToUnixTimeMilliseconds()
        };

        db.PeerIntroductionConsents.Add(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateAsync(PeerIntroductionConsent consent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(consent);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var entity = await db.PeerIntroductionConsents
            .FirstOrDefaultAsync(e => e.RequestId == consent.RequestId.Value, ct)
            .ConfigureAwait(false);

        if (entity is null)
        {
            throw new InvalidOperationException($"PeerIntroductionConsent with RequestId '{consent.RequestId}' not found for update.");
        }

        byte[]? invitationData = consent.Invitation != null
            ? PeerInvitationStorageSerializer.Serialize(consent.Invitation)
            : null;

        entity.Status = (byte)consent.Status;
        entity.InvitationData = invitationData;
        entity.DeclineReason = consent.DeclineReason;
        entity.RespondedAtUnixMs = (ulong?)consent.RespondedAtUtc?.ToUnixTimeMilliseconds();

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<PeerIntroductionConsent?> GetByIdAsync(IntroductionConsentId requestId, CancellationToken ct = default)
    {
        if (!requestId.IsValid)
            return null;

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entity = await db.PeerIntroductionConsents
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.RequestId == requestId.Value, ct)
            .ConfigureAwait(false);

        return entity is null ? null : MapToDomain(entity);
    }

    public async Task<IReadOnlyList<PeerIntroductionConsent>> GetPendingInboundRequestsAsync(PublicIdentityId localIdentityId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var localBytes = localIdentityId.ToByteArray();
        var pendingStatus = (byte)IntroductionStatus.Pending;
        var inboundDirection = (byte)IntroductionDirection.InboundRequest;

        var entities = await db.PeerIntroductionConsents
            .AsNoTracking()
            .Where(e => e.LocalIdentityId == localBytes && e.Status == pendingStatus && e.Direction == inboundDirection)
            .OrderByDescending(e => e.CreatedAtUnixMs)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<PeerIntroductionConsent>> GetAllAsync(PublicIdentityId localIdentityId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var localBytes = localIdentityId.ToByteArray();

        var entities = await db.PeerIntroductionConsents
            .AsNoTracking()
            .Where(e => e.LocalIdentityId == localBytes)
            .OrderByDescending(e => e.CreatedAtUnixMs)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    private PeerIntroductionConsent MapToDomain(PeerIntroductionConsentEntity entity)
    {
        PeerInvitation? invitation = entity.InvitationData is { Length: > 0 }
            ? PeerInvitationStorageSerializer.Deserialize(entity.InvitationData)
            : null;

        DateTimeOffset createdAt = DateTimeOffset.FromUnixTimeMilliseconds((long)entity.CreatedAtUnixMs);
        DateTimeOffset? respondedAt = entity.RespondedAtUnixMs.HasValue
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)entity.RespondedAtUnixMs.Value)
            : null;

        ChannelId? forwardChannelId = entity.ForwardChannelId.HasValue
            ? new ChannelId(entity.ForwardChannelId.Value)
            : null;

        return new PeerIntroductionConsent(
            new IntroductionConsentId(entity.RequestId),
            new ChannelId(entity.ChannelId),
            PublicIdentityId.FromBytes(entity.LocalIdentityId),
            PublicIdentityId.FromBytes(entity.RemotePeerId),
            PublicIdentityId.FromBytes(entity.CandidatePeerId),
            entity.CandidateDisplayName,
            entity.Note,
            (IntroductionDirection)entity.Direction,
            (IntroductionStatus)entity.Status,
            createdAt,
            forwardChannelId,
            invitation,
            entity.DeclineReason,
            respondedAt);
    }
}
