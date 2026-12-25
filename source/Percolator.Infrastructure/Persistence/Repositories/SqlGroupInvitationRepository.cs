// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqlGroupInvitationRepository : IGroupInvitationRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqlGroupInvitationRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task AddAsync(PendingGroupInvitation invitation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var entity = new ChatGroupInvitationEntity
        {
            Id = invitation.InvitationId.Value,
            TargetGroupChannelId = invitation.TargetGroupChannelId.Value,
            GroupName = invitation.GroupName,
            InviterId = invitation.InviterId.ToByteArray(),
            RelayEndpoint = invitation.RelayEndpoint,
            ExpiresAtUnixMs = invitation.ExpiresAtUnixMs,
            Status = (int)invitation.Status,
            RespondedAtUnixMs = invitation.RespondedAtUnixMs,
            GroupMasterKey = invitation.GroupMasterKey,
            GroupPublicParams = invitation.ZkGroupPublicParams,
            Revision = invitation.Revision,
            RelaySigningPublicKey = invitation.RelaySigningPublicKey.Span.ToArray()
        };

        db.ChatGroupInvitations.Add(entity);

        if (invitation.InitialMembers != null)
        {
            for (var i = 0; i < invitation.InitialMembers.Count; i++)
            {
                db.ChatGroupInvitationMembers.Add(new ChatGroupInvitationMemberEntity
                {
                    InvitationId = entity.Id,
                    Ordinal = i,
                    MemberId = invitation.InitialMembers[i].ToByteArray()
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<PendingGroupInvitation?> GetByIdAsync(InvitationId invitationId, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var idStr = invitationId.Value;
        var entity = await db.ChatGroupInvitations
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == idStr, ct);

        if (entity == null)
        {
            return null;
        }

        var members = await LoadMembersAsync(db, new[] { idStr }, ct);
        return ToDomainModel(entity, members);
    }

    public async Task UpdateAsync(PendingGroupInvitation invitation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var idStr = invitation.InvitationId.Value;
        var entity = await db.ChatGroupInvitations
            .FirstOrDefaultAsync(i => i.Id == idStr, ct);

        if (entity == null)
        {
            throw new InvalidOperationException($"PendingGroupInvitation with ID '{idStr}' was not found.");
        }

        entity.Status = (int)invitation.Status;
        entity.RespondedAtUnixMs = invitation.RespondedAtUnixMs;

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<PendingGroupInvitation>> GetAllPendingAsync(CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entities = await db.ChatGroupInvitations
            .AsNoTracking()
            .Where(i => i.Status == (int)GroupInvitationStatus.Pending)
            .ToListAsync(ct);

        var members = await LoadMembersAsync(db, entities.Select(i => i.Id).ToList(), ct);
        return entities.Select(e => ToDomainModel(e, members)).ToList();
    }

    public async Task<int> PurgeExpiredAsync(ulong currentTimestampUnixMs, CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var expired = await db.ChatGroupInvitations
            .Where(i => (long)i.ExpiresAtUnixMs <= (long)currentTimestampUnixMs || i.Status == (int)GroupInvitationStatus.Expired)
            .ToListAsync(ct);

        if (expired.Count == 0)
        {
            return 0;
        }

        // Explicit member cleanup — do not rely on SQLite FK cascade enforcement.
        var expiredIds = expired.Select(i => i.Id).ToList();
        var expiredMembers = await db.ChatGroupInvitationMembers
            .Where(m => expiredIds.Contains(m.InvitationId))
            .ToListAsync(ct);
        db.ChatGroupInvitationMembers.RemoveRange(expiredMembers);
        db.ChatGroupInvitations.RemoveRange(expired);
        await db.SaveChangesAsync(ct);
        return expired.Count;
    }

    private static async Task<Dictionary<string, List<Domain.Identities.PublicIdentityId>>> LoadMembersAsync(
        PercolatorDbContext db,
        IReadOnlyCollection<string> invitationIds,
        CancellationToken ct)
    {
        var memberRows = await db.ChatGroupInvitationMembers
            .AsNoTracking()
            .Where(m => invitationIds.Contains(m.InvitationId))
            .OrderBy(m => m.Ordinal)
            .ToListAsync(ct);

        return memberRows
            .GroupBy(m => m.InvitationId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(m => Domain.Identities.PublicIdentityId.FromBytes(m.MemberId)).ToList());
    }

    private static PendingGroupInvitation ToDomainModel(
        ChatGroupInvitationEntity entity,
        IReadOnlyDictionary<string, List<Domain.Identities.PublicIdentityId>> members)
    {
        var initialMembers = members.TryGetValue(entity.Id, out var list) && list.Count > 0
            ? list
            : null;

        return new PendingGroupInvitation(
            new InvitationId(entity.Id),
            ChannelId.FromGuid(entity.TargetGroupChannelId),
            entity.GroupName,
            Domain.Identities.PublicIdentityId.FromBytes(entity.InviterId),
            entity.RelayEndpoint,
            entity.ExpiresAtUnixMs,
            Domain.Identities.ValueObjects.IdentityKey.FromBytes(entity.RelaySigningPublicKey),
            (GroupInvitationStatus)entity.Status,
            entity.RespondedAtUnixMs,
            initialMembers: initialMembers,
            groupMasterKey: entity.GroupMasterKey,
            zkGroupPublicParams: entity.GroupPublicParams,
            revision: entity.Revision);
    }
}
