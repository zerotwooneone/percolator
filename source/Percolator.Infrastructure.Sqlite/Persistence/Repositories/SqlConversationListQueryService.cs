namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

public sealed class SqlConversationListQueryService : IConversationListQueryService
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbFactory;

    public SqlConversationListQueryService(IDbContextFactory<PercolatorDbContext> dbFactory)
    {
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
    }

    private async Task<TResult> WithContextAsync<TResult>(Func<PercolatorDbContext, Task<TResult>> query)
    {
        await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await query(db).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<ConversationSummaryReadModel>> GetConversationsAsync(
        Domain.Identities.PublicIdentityId currentUserId,
        ulong currentTimestampMs,
        CancellationToken ct = default)
    {
        return WithContextAsync(async db =>
        {
            var currentUserGuid = currentUserId.Value;
            byte[] currentUserBytes = currentUserId.ToByteArray();

            // 1. Identify direct and group channels accessible to current user
            var directChannels = await db.ChatChannels
                .AsNoTracking()
                .Where(c => c.Type == ChatChannelTypes.Direct && (c.OwnerIdentityId == currentUserGuid || c.RemotePeerId == currentUserGuid))
                .ToListAsync(ct).ConfigureAwait(false);

            var groupChannelIds = await db.ChatChannelMembers
                .AsNoTracking()
                .Where(m => m.MemberIdentityId == currentUserGuid)
                .Select(m => m.ChannelId)
                .ToListAsync(ct).ConfigureAwait(false);

            var groupChannels = await db.ChatChannels
                .AsNoTracking()
                .Where(c => c.Type == ChatChannelTypes.Group && groupChannelIds.Contains(c.Id))
                .ToListAsync(ct).ConfigureAwait(false);

            var channels = directChannels.Concat(groupChannels).ToDictionary(c => c.Id);

            if (channels.Count == 0)
            {
                return (IReadOnlyList<ConversationSummaryReadModel>)Array.Empty<ConversationSummaryReadModel>();
            }

            // 2. Batch lookup for contacts, profiles, routing, and relays
            var peerGuids = channels.Values
                .Where(c => c.Type == ChatChannelTypes.Direct)
                .Select(c => c.OwnerIdentityId == currentUserGuid ? c.RemotePeerId : c.OwnerIdentityId)
                .Where(g => g.HasValue)
                .Select(g => g!.Value)
                .Distinct()
                .ToList();

            var contacts = await db.PeerContacts
                .AsNoTracking()
                .Where(c => c.OwnerIdentityId == currentUserGuid && peerGuids.Contains(c.RemotePeerId))
                .ToDictionaryAsync(c => c.RemotePeerId, ct).ConfigureAwait(false);

            var profiles = await db.PeerProfiles
                .AsNoTracking()
                .Where(p => p.OwnerIdentityId == currentUserGuid && peerGuids.Contains(p.PeerId))
                .ToDictionaryAsync(p => p.PeerId, ct).ConfigureAwait(false);

            var routings = await db.PeerMailboxRouting
                .AsNoTracking()
                .Where(r => r.OwnerIdentityId == currentUserGuid && peerGuids.Contains(r.PeerId))
                .ToDictionaryAsync(r => r.PeerId, ct).ConfigureAwait(false);

            var relays = await db.RelayRegistrations
                .AsNoTracking()
                .ToListAsync(ct).ConfigureAwait(false);

            var channelIdList = channels.Keys.ToList();

            // Unread counts pushed into SQL as a GROUP BY — no message rows are
            // materialized. AuthorId is a BLOB: the byte[] equality idiom
            // (m.AuthorId != currentUserBytes) translates to a SQLite blob
            // comparison, same as SqliteRelayPreKeyRepository's RoutingToken checks.
            var unreadCountByChannel = await db.ChatMessages
                .AsNoTracking()
                .Where(m => channelIdList.Contains(m.ChannelId) &&
                            (m.ExpiresAtUnixMs == null || (long)m.ExpiresAtUnixMs > (long)currentTimestampMs) &&
                            m.ReadAtUnixMs == null &&
                            m.AuthorId != currentUserBytes)
                .GroupBy(m => m.ChannelId)
                .Select(g => new { ChannelId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.ChannelId, g => g.Count, ct).ConfigureAwait(false);

            // Latest message per channel — one correlated query per channel,
            // sequential because DbContext is not thread-safe. Returns at most
            // O(channels) rows instead of every unexpired message.
            // Effective ordering matches SqlChatMessageQueryService: receive/send
            // ordering key first, message id as the deterministic same-ms tie-breaker.
            var latestByChannel = new Dictionary<Guid, ChatMessageEntity>(channels.Count);
            foreach (var channelId in channelIdList)
            {
                var latestMessage = await db.ChatMessages
                    .AsNoTracking()
                    .Where(m => m.ChannelId == channelId &&
                                (m.ExpiresAtUnixMs == null || (long)m.ExpiresAtUnixMs > (long)currentTimestampMs))
                    .OrderByDescending(m => m.ReceivedAtUnixMs ?? m.TimestampUnixMs)
                    .ThenByDescending(m => m.Id)
                    .FirstOrDefaultAsync(ct).ConfigureAwait(false);
                if (latestMessage != null)
                {
                    latestByChannel[channelId] = latestMessage;
                }
            }

            var candidateAttachmentMessageIds = latestByChannel.Values
                .Where(m => string.IsNullOrEmpty(m.Content) && !m.IsTombstone)
                .Select(m => m.Id)
                .ToList();

            var attachmentMessageIds = candidateAttachmentMessageIds.Count > 0
                ? (await db.ChatAttachments
                    .AsNoTracking()
                    .Where(a => candidateAttachmentMessageIds.Contains(a.MessageId))
                    .Select(a => a.MessageId)
                    .Distinct()
                    .ToListAsync(ct).ConfigureAwait(false)).ToHashSet()
                : new HashSet<Guid>();

            // 3. Project each channel into ConversationSummaryReadModel (retaining 0-message channels)
            var summaries = new List<ConversationSummaryReadModel>(channels.Count);

            foreach (var channel in channels.Values)
            {
                latestByChannel.TryGetValue(channel.Id, out var latest);
                int unreadCount = unreadCountByChannel.TryGetValue(channel.Id, out int cnt) ? cnt : 0;
                summaries.Add(ProjectChannel(
                    channel, currentUserGuid, contacts, profiles, routings, relays,
                    latest, unreadCount, attachmentMessageIds));
            }

            return (IReadOnlyList<ConversationSummaryReadModel>)summaries
                .OrderByDescending(s => s.LastActivityTimestampUnixMs)
                .ToList();
        });
    }

    public Task<ConversationSummaryReadModel?> GetDirectChannelByPeerAsync(
        Domain.Identities.PublicIdentityId currentUserId,
        Domain.Identities.PublicIdentityId peerId,
        ulong currentTimestampMs,
        CancellationToken ct = default)
    {
        return WithContextAsync(async db =>
        {
            var currentUserGuid = currentUserId.Value;
            var peerGuid = peerId.Value;
            byte[] currentUserBytes = currentUserId.ToByteArray();

            var channel = await db.ChatChannels
                .AsNoTracking()
                .Where(c => c.Type == ChatChannelTypes.Direct &&
                            ((c.OwnerIdentityId == currentUserGuid && c.RemotePeerId == peerGuid) ||
                             (c.OwnerIdentityId == peerGuid && c.RemotePeerId == currentUserGuid)))
                .OrderByDescending(c => c.LastActivityUtc)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (channel is null)
            {
                return null;
            }

            // The same lookups the list path batches — scoped to this one peer/channel.
            var contacts = await db.PeerContacts
                .AsNoTracking()
                .Where(c => c.OwnerIdentityId == currentUserGuid && c.RemotePeerId == peerGuid)
                .ToDictionaryAsync(c => c.RemotePeerId, ct).ConfigureAwait(false);

            var profiles = await db.PeerProfiles
                .AsNoTracking()
                .Where(p => p.OwnerIdentityId == currentUserGuid && p.PeerId == peerGuid)
                .ToDictionaryAsync(p => p.PeerId, ct).ConfigureAwait(false);

            var routings = await db.PeerMailboxRouting
                .AsNoTracking()
                .Where(r => r.OwnerIdentityId == currentUserGuid && r.PeerId == peerGuid)
                .ToDictionaryAsync(r => r.PeerId, ct).ConfigureAwait(false);

            var relays = await db.RelayRegistrations
                .AsNoTracking()
                .ToListAsync(ct).ConfigureAwait(false);

            var latest = await db.ChatMessages
                .AsNoTracking()
                .Where(m => m.ChannelId == channel.Id &&
                            (m.ExpiresAtUnixMs == null || (long)m.ExpiresAtUnixMs > (long)currentTimestampMs))
                .OrderByDescending(m => m.ReceivedAtUnixMs ?? m.TimestampUnixMs)
                .ThenByDescending(m => m.Id)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);

            var unreadCount = await db.ChatMessages
                .AsNoTracking()
                .Where(m => m.ChannelId == channel.Id &&
                            (m.ExpiresAtUnixMs == null || (long)m.ExpiresAtUnixMs > (long)currentTimestampMs) &&
                            m.ReadAtUnixMs == null &&
                            m.AuthorId != currentUserBytes)
                .CountAsync(ct).ConfigureAwait(false);

            var attachmentMessageIds = new HashSet<Guid>();
            if (latest != null && string.IsNullOrEmpty(latest.Content) && !latest.IsTombstone)
            {
                var latestId = latest.Id;
                attachmentMessageIds = (await db.ChatAttachments
                    .AsNoTracking()
                    .Where(a => a.MessageId == latestId)
                    .Select(a => a.MessageId)
                    .ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
            }

            return (ConversationSummaryReadModel?)ProjectChannel(
                channel, currentUserGuid, contacts, profiles, routings, relays,
                latest, unreadCount, attachmentMessageIds);
        });
    }

    private static ConversationSummaryReadModel ProjectChannel(
        ChatChannelEntity channel,
        Guid currentUserGuid,
        IReadOnlyDictionary<Guid, PeerContactEntity> contacts,
        IReadOnlyDictionary<Guid, PeerProfileEntity> profiles,
        IReadOnlyDictionary<Guid, PeerMailboxRoutingEntity> routings,
        IReadOnlyList<RelayRegistrationEntity> relays,
        ChatMessageEntity? latest,
        int unreadCount,
        HashSet<Guid> attachmentMessageIds)
    {
        var kind = channel.Type == ChatChannelTypes.Group ? ConversationChannelKind.Group : ConversationChannelKind.Direct;
        Domain.Identities.PublicIdentityId? remotePeerId = null;
        string title;
        bool isPendingAcceptance = false;
        string? relayEndpoint = channel.RelayEndpoint;

        if (kind == ConversationChannelKind.Direct)
        {
            var remoteGuid = channel.OwnerIdentityId == currentUserGuid ? channel.RemotePeerId : channel.OwnerIdentityId;
            if (remoteGuid.HasValue)
            {
                remotePeerId = new Domain.Identities.PublicIdentityId(remoteGuid.Value);
            }

            if (remoteGuid.HasValue && contacts.TryGetValue(remoteGuid.Value, out var contact) &&
                !string.IsNullOrWhiteSpace(contact.Nickname) &&
                !contact.Nickname.Equals(remoteGuid.Value.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                title = contact.Nickname;
            }
            else if (remoteGuid.HasValue && profiles.TryGetValue(remoteGuid.Value, out var profile) &&
                     !string.IsNullOrWhiteSpace(profile.DisplayName))
            {
                title = profile.DisplayName;
            }
            else if (!string.IsNullOrWhiteSpace(channel.Name))
            {
                title = channel.Name;
            }
            else if (remoteGuid.HasValue)
            {
                title = $"Peer {remoteGuid.Value:N}"[..12];
            }
            else
            {
                title = channel.Id.ToString();
            }

            isPendingAcceptance = (DirectChannelStatus)channel.Status == DirectChannelStatus.PendingAcceptance;

            if (string.IsNullOrWhiteSpace(relayEndpoint) && remoteGuid.HasValue &&
                routings.TryGetValue(remoteGuid.Value, out var routing) &&
                !string.IsNullOrWhiteSpace(routing.RelayEndpoint))
            {
                relayEndpoint = routing.RelayEndpoint;
            }
        }
        else
        {
            title = !string.IsNullOrWhiteSpace(channel.Name) ? channel.Name : "Group";
            isPendingAcceptance = false;
        }

        Domain.Identities.PublicIdentityId? relayIdentityId = null;
        if (!string.IsNullOrWhiteSpace(relayEndpoint))
        {
            var targetEpResult = RelayEndpoint.Create(relayEndpoint);
            if (targetEpResult.IsSuccess)
            {
                var targetEp = targetEpResult.Value!;
                var matchedRelay = relays.FirstOrDefault(r =>
                {
                    var regEpResult = RelayEndpoint.Create(r.Endpoint);
                    return regEpResult.IsSuccess && regEpResult.Value == targetEp;
                });
                if (matchedRelay != null)
                {
                    relayIdentityId = new Domain.Identities.PublicIdentityId(matchedRelay.RelayIdentityId);
                }
            }
        }

        string snippet = string.Empty;
        Domain.Identities.PublicIdentityId? lastAuthorId = null;

        if (latest != null)
        {
            if (latest.IsTombstone)
            {
                snippet = "This message was deleted";
            }
            else if (!string.IsNullOrEmpty(latest.Content))
            {
                snippet = latest.Content;
            }
            else
            {
                bool hasAttachment = attachmentMessageIds.Contains(latest.Id);
                snippet = hasAttachment ? "[Attachment]" : string.Empty;
            }

            lastAuthorId = latest.AuthorId.Length == 16
                ? Domain.Identities.PublicIdentityId.FromBytes(latest.AuthorId)
                : null;
        }

        ulong channelActivityMs = (ulong)Math.Max(0L, channel.LastActivityUtc.ToUnixTimeMilliseconds());
        ulong lastActivityTimestamp = latest is null
            ? channelActivityMs
            : latest.ReceivedAtUnixMs ?? latest.TimestampUnixMs;

        // Group-only avatar hint: every avatar mutation rewrites the serialized
        // reference, so its hash flips on set/change and goes null on clear.
        string? avatarHash = kind == ConversationChannelKind.Group
            && channel.GroupAvatarSerializedReference is { } serializedReference
            ? Convert.ToHexString(SHA256.HashData(serializedReference))[..16]
            : null;

        return new ConversationSummaryReadModel(
            ChannelId.FromGuid(channel.Id),
            kind,
            remotePeerId,
            title,
            snippet,
            lastActivityTimestamp,
            unreadCount,
            lastAuthorId,
            isPendingAcceptance,
            relayEndpoint,
            relayIdentityId,
            avatarHash);
    }
}
