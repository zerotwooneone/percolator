using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;

namespace Percolator.Application.Profiles.Events;

public sealed record PeerProfileUpdatedApplicationEvent(
    PublicIdentityId OwnerIdentityId,
    PublicIdentityId PeerId,
    uint Revision,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
