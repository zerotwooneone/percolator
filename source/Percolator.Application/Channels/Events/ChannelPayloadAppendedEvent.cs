using Percolator.Domain.Channels.Events;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.PluginSdk.Events;
using Percolator.SourceGenerators;

namespace Percolator.Application.Channels.Events;

/// <summary>
/// Application event dispatched when a payload/message is appended to a direct or group channel.
/// </summary>
[MapFromDomainEvent(typeof(PayloadAppendedEvent))]
public sealed partial record ChannelPayloadAppendedEvent : IApplicationEvent
{
    public Guid EventId { get; init; }
    public DateTimeOffset OccurredOnUtc { get; init; }
    public ChannelId ChannelId { get; init; }
    public PayloadId PayloadId { get; init; }
}
