using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Channels.Events;

/// <summary>
/// Raised when an admin sets, replaces, or clears the group's avatar
/// (Signal GV2 group profile parity).
/// </summary>
public sealed record GroupAvatarChangedEvent(
    ChannelId ChannelId,
    PublicIdentityId ActorId,
    GroupAvatarState NewAvatar,
    EpochNumber NewEpoch,
    DateTimeOffset OccurredOnUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
