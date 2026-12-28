namespace Percolator.Application.Connections.Events;

using System;
using System.Collections.Generic;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;

/// <summary>
/// Published after a persona has been unlinked from a relay and the relay-scoped
/// channels/state for that persona were removed.
/// </summary>
public sealed record PersonaRelayUnlinkedEvent(
    PublicIdentityId OwnerIdentityId,
    PublicIdentityId RelayIdentityId,
    IReadOnlyList<ChannelId> RemovedChannelIds,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
