using Percolator.PluginSdk.Events;

namespace Percolator.Application.Delivery.Events;

public sealed record RelayQueuedEnvelopesPrunedEvent(
    Guid EventId,
    DateTimeOffset OccurredOnUtc,
    int PurgedCount) : IApplicationEvent;
