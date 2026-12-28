namespace Percolator.Application.Connections.Events;

using System;
using System.Collections.Generic;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;

/// <summary>
/// Published after a peer contact (and all of its channels/messages/crypto state) has
/// been deleted or blocked for the owning persona.
/// </summary>
public sealed record PeerContactDeletedEvent(
    PublicIdentityId OwnerIdentityId,
    PublicIdentityId RemotePeerId,
    IReadOnlyList<ChannelId> DeletedChannelIds,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
