namespace Percolator.Application.Ports;

using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

public sealed record GroupSendEndorsementCacheEntry(
    IReadOnlyDictionary<PublicIdentityId, GroupSendEndorsementBytes> PerMember,
    ulong ExpirationEpochSeconds);

/// <summary>
/// Process-local group-send endorsement cache. Endorsements are replaced wholesale whenever
/// the relay issues a fresh response for a group roster epoch.
/// </summary>
public interface IGroupSendEndorsementStore
{
    bool TryGet(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        out GroupSendEndorsementCacheEntry? entry);

    void Set(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        GroupSendEndorsementCacheEntry entry);

    void Remove(ChannelId channelId, PublicIdentityId localOwnerId);
}
