namespace Percolator.Application.Services;

using System.Collections.Concurrent;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

public sealed class InMemoryGroupSendEndorsementStore : IGroupSendEndorsementStore
{
    private readonly ConcurrentDictionary<CacheKey, GroupSendEndorsementCacheEntry> _entries = new();

    public bool TryGet(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        out GroupSendEndorsementCacheEntry? entry)
    {
        if (_entries.TryGetValue(new CacheKey(channelId, localOwnerId), out var cached))
        {
            entry = cached;
            return true;
        }

        entry = null;
        return false;
    }

    public void Set(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        GroupSendEndorsementCacheEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entries[new CacheKey(channelId, localOwnerId)] = entry;
    }

    public void Remove(ChannelId channelId, PublicIdentityId localOwnerId)
    {
        _entries.TryRemove(new CacheKey(channelId, localOwnerId), out _);
    }

    private readonly record struct CacheKey(ChannelId ChannelId, PublicIdentityId LocalOwnerId);
}
