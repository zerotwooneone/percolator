using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.PluginSdk.Events;

/// <summary>
/// Application event dispatched when a payload/message is appended to a direct or group channel.
/// Subscribed by UI state services and facades to trigger real-time chat transcript reloads.
/// </summary>
public sealed record ChannelPayloadAppendedEvent(
    ChannelId ChannelId,
    PayloadId PayloadId,
    DateTimeOffset OccurredOnUtc,
    PublicIdentityId OwnerIdentityId = default,
    PublicIdentityId SenderIdentityId = default) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
