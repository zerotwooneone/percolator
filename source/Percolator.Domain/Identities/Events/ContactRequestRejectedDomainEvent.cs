using Percolator.Domain.Common;

namespace Percolator.Domain.Identities.Events;

public sealed record ContactRequestRejectedDomainEvent(
    PublicIdentityId OwnerIdentityId,
    PublicIdentityId RemotePeerId,
    bool IsBlocked,
    DateTimeOffset OccurredOnUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
