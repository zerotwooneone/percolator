namespace Percolator.Application.Connections.Events;

using System;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;

/// <summary>
/// Published after all message history on a channel has been wiped for the owning persona.
/// </summary>
public sealed record ChannelHistoryClearedEvent(
    PublicIdentityId OwnerIdentityId,
    ChannelId ChannelId,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
