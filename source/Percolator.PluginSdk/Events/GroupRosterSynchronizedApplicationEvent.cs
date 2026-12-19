using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

namespace Percolator.PluginSdk.Events;

public sealed record GroupRosterSynchronizedApplicationEvent(
    ChannelId ChannelId,
    PublicIdentityId LocalOwnerId,
    EpochNumber Epoch,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
