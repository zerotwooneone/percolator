using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Channels.Events;

/// <summary>
/// Raised when an admin sets, edits, or clears the group's description
/// (Signal GV2 group profile parity). <see cref="NewDescription"/> is
/// <c>null</c> when the description was cleared.
/// </summary>
public sealed record GroupDescriptionChangedEvent(
    ChannelId ChannelId,
    PublicIdentityId ActorId,
    GroupDescription? NewDescription,
    EpochNumber NewEpoch,
    DateTimeOffset OccurredOnUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
