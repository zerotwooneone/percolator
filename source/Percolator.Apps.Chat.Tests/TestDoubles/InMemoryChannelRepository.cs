using System.Collections.Concurrent;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

public sealed class InMemoryChannelRepository : IChannelRepository
{
    private readonly ConcurrentDictionary<ChannelId, DirectChannel> _directChannels = new();
    private readonly ConcurrentDictionary<ChannelId, GroupChannel> _groupChannels = new();

    public Task<DirectChannel?> GetDirectByIdAsync(ChannelId id, CancellationToken cancellationToken = default)
    {
        _directChannels.TryGetValue(id, out var channel);
        return Task.FromResult(channel);
    }

    public Task<DirectChannel?> GetDirectByPeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken cancellationToken = default)
    {
        var channel = _directChannels.Values.FirstOrDefault(c =>
            (c.OwnerIdentityId == ownerId && c.RemotePeerId == remotePeerId) ||
            (c.OwnerIdentityId == remotePeerId && c.RemotePeerId == ownerId));
        return Task.FromResult(channel);
    }

    public Task<IReadOnlyList<DirectChannel>> GetDirectChannelsByPeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken cancellationToken = default)
    {
        var channels = _directChannels.Values
            .Where(c => c.OwnerIdentityId == ownerId && c.RemotePeerId == remotePeerId)
            .ToList();
        return Task.FromResult<IReadOnlyList<DirectChannel>>(channels);
    }

    public Task<GroupChannel?> GetGroupByIdAsync(ChannelId id, CancellationToken cancellationToken = default)
    {
        _groupChannels.TryGetValue(id, out var channel);
        // Deep-copy on load: callers must never observe uncommitted in-place mutations
        // made to other instances — a real repository rehydrates from persisted state.
        return Task.FromResult(channel is null ? null : CopyGroup(channel));
    }

    public Task<IReadOnlyList<GroupChannel>> GetAllGroupsForOwnerAsync(PublicIdentityId ownerId, CancellationToken cancellationToken = default)
    {
        var list = _groupChannels.Values
            .Where(g => g.Members.Any(m => m.Id == ownerId))
            .Select(CopyGroup)
            .ToList();
        return Task.FromResult<IReadOnlyList<GroupChannel>>(list);
    }

    public Task SaveDirectAsync(DirectChannel channel, CancellationToken cancellationToken = default)
    {
        _directChannels[channel.Id] = channel;
        return Task.CompletedTask;
    }

    public Task SaveGroupAsync(GroupChannel channel, CancellationToken cancellationToken = default)
    {
        // Deep-copy on save: subsequent in-place mutation of the caller's instance
        // must not corrupt the committed representation.
        _groupChannels[channel.Id] = CopyGroup(channel);
        return Task.CompletedTask;
    }

    private static GroupChannel CopyGroup(GroupChannel source)
    {
        var members = source.Members
            .Select(m => new ChannelMember(m.Id, m.Role, m.State, m.ProfileCredential))
            .ToList();
        return GroupChannel.Rehydrate(
            source.Id,
            source.Name,
            source.CurrentEpoch,
            source.CreatedAtUtc,
            source.LastActivityUtc,
            members,
            source.Payloads,
            source.RelayEndpoint,
            source.DisappearingMessageTimerSeconds,
            relayIdentityId: source.RelayIdentityId,
            avatar: source.Avatar,
            description: source.Description);
    }
}
