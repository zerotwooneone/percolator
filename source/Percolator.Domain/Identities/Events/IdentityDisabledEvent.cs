using Percolator.Domain.Common;

namespace Percolator.Domain.Identities.Events;

public sealed record IdentityDisabledEvent(
    PublicIdentityId IdentityId,
    DateTimeOffset OccurredOnUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
