using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;

namespace Percolator.Application.Profiles.Events;

public sealed record LocalPersonaProfileUpdatedEvent(
    PublicIdentityId PersonaId,
    string DisplayName,
    string? StatusBio,
    uint Revision,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
