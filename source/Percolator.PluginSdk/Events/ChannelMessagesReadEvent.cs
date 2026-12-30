using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.PluginSdk.Events;

/// <summary>
/// Application event dispatched when messages in a direct or group channel are marked read
/// locally. Subscribed by UI state services to refresh unread badges and relay unread
/// counts after <c>MarkAsRead</c> runs — including the local-only path where no
/// <see cref="ChannelPayloadAppendedEvent"/> fires.
/// </summary>
public sealed record ChannelMessagesReadEvent(
    ChannelId ChannelId,
    PayloadId UpToPayloadId,
    DateTimeOffset OccurredOnUtc,
    PublicIdentityId OwnerIdentityId,
    PublicIdentityId ReaderIdentityId) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
