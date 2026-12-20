using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;

namespace Percolator.Domain.Channels.Events;

public sealed record MemberProfileUpdatedEvent(
    ChannelId ChannelId,
    PublicIdentityId MemberId,
    uint ProfileRevision,
    EpochNumber Epoch,
    DateTimeOffset OccurredOnUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
