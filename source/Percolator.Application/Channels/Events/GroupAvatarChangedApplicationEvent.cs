using Percolator.Domain.Channels.Events;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.PluginSdk.Events;
using Percolator.SourceGenerators;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Channels.Events;

[MapFromDomainEvent(typeof(GroupAvatarChangedEvent))]
public sealed partial record GroupAvatarChangedApplicationEvent : IApplicationEvent
{
    public Guid EventId { get; init; }
    public DateTimeOffset OccurredOnUtc { get; init; }
    public ChannelId ChannelId { get; init; }
    public PublicIdentityId ActorId { get; init; }
    public GroupAvatarState NewAvatar { get; init; } = new GroupAvatarState.None();
    public EpochNumber NewEpoch { get; init; }
}
