// SPECIFICATION GOVERNANCE: Read Percolator.Infrastructure/spec/repository.spec.md before modifying this file.

namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqliteChannelRepository : IChannelRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbContextFactory;

    public SqliteChannelRepository(IDbContextFactory<PercolatorDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<DirectChannel?> GetDirectByIdAsync(ChannelId id, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var channelIdGuid = id.Value;
        var entity = await db.ChatChannels
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == channelIdGuid && c.Type == ChatChannelTypes.Direct, cancellationToken);

        if (entity == null || !entity.OwnerIdentityId.HasValue || !entity.RemotePeerId.HasValue)
        {
            return null;
        }

        var payloads = await LoadPayloadsAsync(db, channelIdGuid, cancellationToken);

        return DirectChannel.Rehydrate(
            id,
            new Domain.Identities.PublicIdentityId(entity.OwnerIdentityId.Value),
            new Domain.Identities.PublicIdentityId(entity.RemotePeerId.Value),
            entity.CreatedAtUtc,
            entity.LastActivityUtc,
            payloads,
            (DirectChannelStatus)entity.Status,
            !string.IsNullOrWhiteSpace(entity.RelayEndpoint) ? RelayEndpoint.Parse(entity.RelayEndpoint) : null,
            entity.DisappearingMessageTimerSeconds, entity.RelayIdentityId.HasValue ? new Domain.Identities.PublicIdentityId(entity.RelayIdentityId.Value) : null);
    }

    public async Task<DirectChannel?> GetDirectByPeerAsync(Domain.Identities.PublicIdentityId ownerId, Domain.Identities.PublicIdentityId remotePeerId, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var remoteGuid = remotePeerId.Value;

        var entity = await db.ChatChannels
            .AsNoTracking()
            .FirstOrDefaultAsync(
                c => c.Type == ChatChannelTypes.Direct &&
                     c.OwnerIdentityId == ownerGuid &&
                     c.RemotePeerId == remoteGuid,
                cancellationToken);

        if (entity == null)
        {
            return null;
        }

        var payloads = await LoadPayloadsAsync(db, entity.Id, cancellationToken);

        return DirectChannel.Rehydrate(
            new ChannelId(entity.Id),
            ownerId,
            remotePeerId,
            entity.CreatedAtUtc,
            entity.LastActivityUtc,
            payloads,
            (DirectChannelStatus)entity.Status,
            !string.IsNullOrWhiteSpace(entity.RelayEndpoint) ? RelayEndpoint.Parse(entity.RelayEndpoint) : null,
            entity.DisappearingMessageTimerSeconds, entity.RelayIdentityId.HasValue ? new Domain.Identities.PublicIdentityId(entity.RelayIdentityId.Value) : null);
    }

    public async Task<IReadOnlyList<DirectChannel>> GetDirectChannelsByPeerAsync(Domain.Identities.PublicIdentityId ownerId, Domain.Identities.PublicIdentityId remotePeerId, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;
        var remoteGuid = remotePeerId.Value;

        var entities = await db.ChatChannels
            .AsNoTracking()
            .Where(c => c.Type == ChatChannelTypes.Direct && c.OwnerIdentityId == ownerGuid && c.RemotePeerId == remoteGuid)
            .ToListAsync(cancellationToken);

        var channels = new List<DirectChannel>(entities.Count);
        foreach (var entity in entities)
        {
            var payloads = await LoadPayloadsAsync(db, entity.Id, cancellationToken);
            channels.Add(DirectChannel.Rehydrate(
                new ChannelId(entity.Id),
                ownerId,
                remotePeerId,
                entity.CreatedAtUtc,
                entity.LastActivityUtc,
                payloads,
                (DirectChannelStatus)entity.Status,
                !string.IsNullOrWhiteSpace(entity.RelayEndpoint) ? RelayEndpoint.Parse(entity.RelayEndpoint) : null,
                entity.DisappearingMessageTimerSeconds, entity.RelayIdentityId.HasValue ? new Domain.Identities.PublicIdentityId(entity.RelayIdentityId.Value) : null));
        }

        return channels;
    }

    public async Task<GroupChannel?> GetGroupByIdAsync(ChannelId id, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var channelIdGuid = id.Value;
        var entity = await db.ChatChannels
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == channelIdGuid && c.Type == ChatChannelTypes.Group, cancellationToken);

        if (entity == null)
        {
            return null;
        }

        var memberEntities = await db.ChatChannelMembers
            .AsNoTracking()
            .Where(m => m.ChannelId == channelIdGuid)
            .ToListAsync(cancellationToken);

        var members = memberEntities.Select(MapMemberToDomain).ToList();

        var payloads = await LoadPayloadsAsync(db, channelIdGuid, cancellationToken);
        var epoch = entity.CurrentEpoch.HasValue ? new EpochNumber(entity.CurrentEpoch.Value) : EpochNumber.Genesis;

        var (avatar, description) = MapGroupProfileToDomain(entity);

        return GroupChannel.Rehydrate(
            id,
            entity.Name,
            epoch,
            entity.CreatedAtUtc,
            entity.LastActivityUtc,
            members,
            payloads,
            !string.IsNullOrWhiteSpace(entity.RelayEndpoint) ? RelayEndpoint.Parse(entity.RelayEndpoint) : null,
            entity.DisappearingMessageTimerSeconds, entity.RelayIdentityId.HasValue ? new Domain.Identities.PublicIdentityId(entity.RelayIdentityId.Value) : null,
            avatar,
            description);
    }

    public async Task<IReadOnlyList<GroupChannel>> GetAllGroupsForOwnerAsync(Domain.Identities.PublicIdentityId ownerId, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var ownerGuid = ownerId.Value;

        // Find channel IDs where owner is a member
        var channelIds = await db.ChatChannelMembers
            .AsNoTracking()
            .Where(m => m.MemberIdentityId == ownerGuid)
            .Select(m => m.ChannelId)
            .ToListAsync(cancellationToken);

        var entities = await db.ChatChannels
            .AsNoTracking()
            .Where(c => c.Type == ChatChannelTypes.Group && channelIds.Contains(c.Id))
            .ToListAsync(cancellationToken);

        var result = new List<GroupChannel>(entities.Count);
        foreach (var entity in entities)
        {
            var memberEntities = await db.ChatChannelMembers
                .AsNoTracking()
                .Where(m => m.ChannelId == entity.Id)
                .ToListAsync(cancellationToken);

            var members = memberEntities.Select(MapMemberToDomain).ToList();

            var epoch = entity.CurrentEpoch.HasValue ? new EpochNumber(entity.CurrentEpoch.Value) : EpochNumber.Genesis;
            var (avatar, description) = MapGroupProfileToDomain(entity);

            result.Add(GroupChannel.Rehydrate(
                new ChannelId(entity.Id),
                entity.Name,
                epoch,
                entity.CreatedAtUtc,
                entity.LastActivityUtc,
                members,
                payloads: null,
                relayEndpoint: !string.IsNullOrWhiteSpace(entity.RelayEndpoint) ? RelayEndpoint.Parse(entity.RelayEndpoint) : null,
                disappearingMessageTimerSeconds: entity.DisappearingMessageTimerSeconds, relayIdentityId: entity.RelayIdentityId.HasValue ? new Domain.Identities.PublicIdentityId(entity.RelayIdentityId.Value) : null,
                avatar: avatar,
                description: description));
        }

        return result;
    }

    public async Task SaveDirectAsync(DirectChannel channel, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var attemptedInsert = await UpsertDirectAsync(db, channel, cancellationToken).ConfigureAwait(false);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException) when (attemptedInsert)
        {
            // Loser of a concurrent-insert race on the deterministic ChannelId PK:
            // the row now exists — retry once on a fresh context where the update
            // branch applies idempotently.
            await using var retry = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await UpsertDirectAsync(retry, channel, cancellationToken).ConfigureAwait(false);
            await retry.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <returns><c>true</c> when the insert branch ran (the row was absent at read time).</returns>
    private static async Task<bool> UpsertDirectAsync(
        PercolatorDbContext db, DirectChannel channel, CancellationToken cancellationToken)
    {
        var channelIdGuid = channel.Id.Value;
        var ownerGuid = channel.OwnerIdentityId.Value;
        var remoteGuid = channel.RemotePeerId.Value;

        var existing = await db.ChatChannels
            .FirstOrDefaultAsync(c => c.Id == channelIdGuid, cancellationToken);

        var inserted = false;
        if (existing == null)
        {
            var entity = new ChatChannelEntity
            {
                Id = channelIdGuid,
                Type = ChatChannelTypes.Direct,
                Name = string.Empty,
                OwnerIdentityId = ownerGuid,
                RemotePeerId = remoteGuid,
                CurrentEpoch = null,
                CreatedAtUtc = channel.CreatedAtUtc,
                LastActivityUtc = channel.LastActivityUtc,
                Status = (int)channel.Status,
                RelayEndpoint = channel.RelayEndpoint?.ToString(),
                RelayIdentityId = channel.RelayIdentityId?.Value,
                DisappearingMessageTimerSeconds = channel.DisappearingMessageTimerSeconds
            };
            await db.ChatChannels.AddAsync(entity, cancellationToken);
            inserted = true;
        }
        else
        {
            existing.LastActivityUtc = channel.LastActivityUtc;
            existing.Status = (int)channel.Status;
            existing.RelayEndpoint = channel.RelayEndpoint?.ToString();
            existing.RelayIdentityId = channel.RelayIdentityId?.Value;
            existing.DisappearingMessageTimerSeconds = channel.DisappearingMessageTimerSeconds;
        }

        await SyncPayloadsAsync(db, channelIdGuid, channel.Payloads, cancellationToken);
        return inserted;
    }

    public async Task SaveGroupAsync(GroupChannel channel, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await UpsertGroupAsync(db, channel, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task UpsertGroupAsync(PercolatorDbContext db, GroupChannel channel, CancellationToken cancellationToken)
    {

        var channelIdGuid = channel.Id.Value;

        var existing = await db.ChatChannels
            .FirstOrDefaultAsync(c => c.Id == channelIdGuid, cancellationToken);

        if (existing == null)
        {
            var entity = new ChatChannelEntity
            {
                Id = channelIdGuid,
                Type = ChatChannelTypes.Group,
                Name = channel.Name,
                OwnerIdentityId = null,
                RemotePeerId = null,
                CurrentEpoch = channel.CurrentEpoch.Value,
                CreatedAtUtc = channel.CreatedAtUtc,
                LastActivityUtc = channel.LastActivityUtc,
                Status = 0,
                RelayEndpoint = channel.RelayEndpoint?.ToString(),
                RelayIdentityId = channel.RelayIdentityId?.Value,
                DisappearingMessageTimerSeconds = channel.DisappearingMessageTimerSeconds
            };
            MapGroupProfileToEntity(channel, entity);
            await db.ChatChannels.AddAsync(entity, cancellationToken);
        }
        else
        {
            existing.Name = channel.Name;
            existing.CurrentEpoch = channel.CurrentEpoch.Value;
            existing.LastActivityUtc = channel.LastActivityUtc;
            existing.RelayEndpoint = channel.RelayEndpoint?.ToString();
            existing.RelayIdentityId = channel.RelayIdentityId?.Value;
            existing.DisappearingMessageTimerSeconds = channel.DisappearingMessageTimerSeconds;
            MapGroupProfileToEntity(channel, existing);
        }

        // Sync members
        var existingMembers = await db.ChatChannelMembers
            .Where(m => m.ChannelId == channelIdGuid)
            .ToListAsync(cancellationToken);

        var currentMembers = channel.Members.ToDictionary(m => m.Id.Value);
        var existingMemberGuids = existingMembers.ToDictionary(m => m.MemberIdentityId);

        // Add/Update
        foreach (var (guid, member) in currentMembers)
        {
            if (!existingMemberGuids.TryGetValue(guid, out var existingMember))
            {
                var newEntity = new ChatChannelMemberEntity
                {
                    ChannelId = channelIdGuid,
                    MemberIdentityId = guid
                };
                MapMemberToEntity(member, newEntity);
                await db.ChatChannelMembers.AddAsync(newEntity, cancellationToken);
            }
            else
            {
                MapMemberToEntity(member, existingMember);
            }
        }

        // Remove deleted
        foreach (var (guid, toRemove) in existingMemberGuids)
        {
            if (!currentMembers.ContainsKey(guid))
            {
                db.ChatChannelMembers.Remove(toRemove);
            }
        }

        await SyncPayloadsAsync(db, channelIdGuid, channel.Payloads, cancellationToken);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static ChannelMember MapMemberToDomain(ChatChannelMemberEntity entity)
    {
        var stateChangedAtUtc = entity.StateChangedAtUtc ?? default;
        MembershipState state = entity.MembershipStatus switch
        {
            0 => new MembershipState.Active(
                new EpochNumber(entity.JoinedAtEpoch ?? 0),
                stateChangedAtUtc),
            1 => new MembershipState.Invited(
                entity.InvitedByIdentityId.HasValue
                    ? new Domain.Identities.PublicIdentityId(entity.InvitedByIdentityId.Value)
                    : throw new InvalidOperationException($"Invited member {entity.MemberIdentityId} in channel {entity.ChannelId} is missing InvitedByIdentityId."),
                stateChangedAtUtc),
            2 => new MembershipState.Declined(stateChangedAtUtc),
            3 => new MembershipState.Expired(stateChangedAtUtc),
            _ => throw new InvalidOperationException($"Unknown membership status {entity.MembershipStatus} for member {entity.MemberIdentityId}.")
        };

        GroupMemberProfileCredential? cred = null;
        bool hasAnyCredCol = entity.MemberProfileKey is not null
            || entity.MemberIdentityPublicKey is not null
            || entity.MemberProfileRevision.HasValue
            || entity.MemberProfileSignature is not null;
        if (hasAnyCredCol)
        {
            if (entity.MembershipStatus != 0 ||
                entity.MemberProfileKey is not { Length: 32 } ||
                entity.MemberIdentityPublicKey is not { Length: 32 } ||
                entity.MemberProfileSignature is not { Length: 64 } ||
                entity.MemberProfileRevision is not >= 1)
            {
                throw new InvalidOperationException(
                    $"Corrupt profile credential columns for member {entity.MemberIdentityId} in channel {entity.ChannelId}.");
            }

            cred = new GroupMemberProfileCredential(
                entity.MemberProfileKey,
                Domain.Identities.ValueObjects.IdentityKey.FromSpan(entity.MemberIdentityPublicKey),
                entity.MemberProfileRevision.Value,
                entity.MemberProfileSignature);
        }

        return new ChannelMember(
            new Domain.Identities.PublicIdentityId(entity.MemberIdentityId),
            (ChannelRole)entity.Role,
            state,
            cred);
    }

    /// <summary>
    /// Shared entity→domain mapping for the group profile columns (Signal GV2 parity).
    /// <see cref="GroupAvatarState.None"/> whenever the serialized reference column is
    /// absent; the optional metadata columns mirror the blob reference descriptor.
    /// </summary>
    internal static (GroupAvatarState Avatar, GroupDescription? Description) MapGroupProfileToDomain(ChatChannelEntity entity)
    {
        GroupAvatarState avatar = entity.GroupAvatarSerializedReference is { Length: > 0 } serialized
            ? new GroupAvatarState.Custom(new EncryptedGroupAvatar(
                serialized,
                entity.GroupAvatarPlaintextSizeBytes ?? 0,
                entity.GroupAvatarMimeType ?? string.Empty,
                entity.GroupAvatarWidth,
                entity.GroupAvatarHeight))
            : new GroupAvatarState.None();

        GroupDescription? description = entity.GroupDescription is { Length: > 0 } text
            ? GroupDescription.Create(text).Value
            : null;

        return (avatar, description);
    }

    /// <summary>
    /// Domain→entity mapping for the group profile columns. Writing is all-or-nothing:
    /// a <see cref="GroupAvatarState.None"/> clears every avatar column so a stale
    /// serialized reference can never linger under a cleared avatar.
    /// </summary>
    internal static void MapGroupProfileToEntity(GroupChannel channel, ChatChannelEntity entity)
    {
        entity.GroupDescription = channel.Description?.Value;

        if (channel.Avatar is GroupAvatarState.Custom custom)
        {
            entity.GroupAvatarSerializedReference = custom.Avatar.SerializedReference;
            entity.GroupAvatarPlaintextSizeBytes = custom.Avatar.PlaintextSizeBytes;
            entity.GroupAvatarMimeType = custom.Avatar.MimeType;
            entity.GroupAvatarWidth = custom.Avatar.Width;
            entity.GroupAvatarHeight = custom.Avatar.Height;
        }
        else
        {
            entity.GroupAvatarSerializedReference = null;
            entity.GroupAvatarPlaintextSizeBytes = null;
            entity.GroupAvatarMimeType = null;
            entity.GroupAvatarWidth = null;
            entity.GroupAvatarHeight = null;
        }
    }

    private static void MapMemberToEntity(ChannelMember member, ChatChannelMemberEntity entity)
    {
        entity.Role = (int)member.Role;
        switch (member.State)
        {
            case MembershipState.Active active:
                entity.MembershipStatus = 0;
                entity.JoinedAtEpoch = active.JoinedAtEpoch.Value;
                entity.InvitedByIdentityId = null;
                entity.StateChangedAtUtc = active.JoinedAtUtc;
                break;
            case MembershipState.Invited invited:
                entity.MembershipStatus = 1;
                entity.JoinedAtEpoch = null;
                entity.InvitedByIdentityId = invited.InvitedBy.Value;
                entity.StateChangedAtUtc = invited.InvitedAtUtc;
                break;
            case MembershipState.Declined declined:
                entity.MembershipStatus = 2;
                entity.JoinedAtEpoch = null;
                entity.InvitedByIdentityId = null;
                entity.StateChangedAtUtc = declined.DeclinedAtUtc;
                break;
            case MembershipState.Expired expired:
                entity.MembershipStatus = 3;
                entity.JoinedAtEpoch = null;
                entity.InvitedByIdentityId = null;
                entity.StateChangedAtUtc = expired.ExpiredAtUtc;
                break;
        }

        if (member.IsActive && member.ProfileCredential is { } cred)
        {
            entity.MemberProfileKey = cred.ProfileKeySpan.ToArray();
            entity.MemberIdentityPublicKey = cred.IdentityPublicKey.Span.ToArray();
            entity.MemberProfileRevision = cred.ProfileRevision;
            entity.MemberProfileSignature = cred.CredentialSignatureSpan.ToArray();
        }
        else
        {
            entity.MemberProfileKey = null;
            entity.MemberIdentityPublicKey = null;
            entity.MemberProfileRevision = null;
            entity.MemberProfileSignature = null;
        }
    }

    private static async Task<List<ChannelPayload>> LoadPayloadsAsync(PercolatorDbContext db, Guid channelIdGuid, CancellationToken cancellationToken)
    {
        var entities = await db.ChatChannelPayloads
            .AsNoTracking()
            .Where(p => p.ChannelId == channelIdGuid)
            .OrderBy(p => p.SentAtUtc)
            .ToListAsync(cancellationToken);

        return entities.Select(p => new ChannelPayload(
            new PayloadId(p.Id),
            new ChannelId(p.ChannelId),
            new Domain.Identities.PublicIdentityId(p.AuthorId),
            new DeviceId(p.AuthorDeviceId),
            p.EncryptedPayload,
            p.SentAtUtc)).ToList();
    }

    private static async Task SyncPayloadsAsync(PercolatorDbContext db, Guid channelIdGuid, IReadOnlyList<ChannelPayload> payloads, CancellationToken cancellationToken)
    {
        if (payloads.Count == 0) return;

        var existingIds = await db.ChatChannelPayloads
            .Where(p => p.ChannelId == channelIdGuid)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);

        var existingSet = new HashSet<Guid>(existingIds);

        foreach (var payload in payloads)
        {
            if (!existingSet.Contains(payload.Id.Value))
            {
                await db.ChatChannelPayloads.AddAsync(new ChatChannelPayloadEntity
                {
                    Id = payload.Id.Value,
                    ChannelId = channelIdGuid,
                    AuthorId = payload.AuthorId.Value,
                    AuthorDeviceId = payload.AuthorDeviceId.Value,
                    EncryptedPayload = payload.EncryptedPayload.ToArray(),
                    SentAtUtc = payload.SentAtUtc
                }, cancellationToken);
            }
        }
    }
}
