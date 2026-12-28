using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

namespace Percolator.PluginSdk.Events;

/// <summary>
/// Immutable fact that a sender key distribution message was processed and a sender key
/// installed for a group channel - published so the drain scheduler can replay pending
/// ingress envelopes that were spooled with retriable SENDER_KEY_MISSING lag.
/// </summary>
public sealed record SenderKeyInstalledApplicationEvent(
    ChannelId ChannelId,
    PublicIdentityId LocalOwnerId,
    PublicIdentityId SenderIdentityId,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
