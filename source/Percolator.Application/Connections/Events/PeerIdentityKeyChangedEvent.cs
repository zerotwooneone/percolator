namespace Percolator.Application.Connections.Events;

using System;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;

/// <summary>
/// Published when an inbound observation accepts a rotated peer identity key:
/// decryption proceeds, but the peer is flagged unverified and outbound sends
/// halt until the user acknowledges the change.
/// </summary>
public sealed record PeerIdentityKeyChangedEvent(
    PublicIdentityId OwnerIdentityId,
    PublicIdentityId PeerId,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
