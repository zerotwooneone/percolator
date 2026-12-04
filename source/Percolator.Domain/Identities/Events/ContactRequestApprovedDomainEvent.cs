using Percolator.Domain.Common;
using Percolator.Domain.Identities.Model;

namespace Percolator.Domain.Identities.Events;

public sealed record ContactRequestApprovedDomainEvent(
    PublicIdentityId OwnerIdentityId,
    PublicIdentityId RemotePeerId,
    PeerTrustLevel TrustLevel,
    DateTimeOffset OccurredOnUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
