using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Channels.Events;

public sealed record MemberInvitedEvent(
    ChannelId ChannelId,
    PublicIdentityId MemberId,
    PublicIdentityId InvitedBy,
    ChannelRole Role,
    EpochNumber NewEpoch,
    DateTimeOffset OccurredOnUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
