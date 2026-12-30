using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.PluginSdk.Events;

/// <summary>
/// Application event dispatched when a channel's disappearing-message timer changes —
/// either by local user action or by an inbound <c>ExpirationTimerUpdate</c> payload.
/// Kept distinct from <see cref="ChannelPayloadAppendedEvent"/> so subscribers can refresh
/// timer/inspector surfaces without triggering new-message notification fanout.
/// </summary>
public sealed record ChannelDisappearingTimerChangedEvent(
    ChannelId ChannelId,
    uint? TimerSeconds,
    DateTimeOffset OccurredOnUtc,
    PublicIdentityId OwnerIdentityId,
    PublicIdentityId SenderIdentityId) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
