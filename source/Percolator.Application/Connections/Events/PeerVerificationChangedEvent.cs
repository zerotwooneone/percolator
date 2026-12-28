namespace Percolator.Application.Connections.Events;

using System;
using Percolator.Application.Ports;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;

/// <summary>
/// Published when the user acknowledges a key change or toggles out-of-band
/// verification for a peer.
/// </summary>
public sealed record PeerVerificationChangedEvent(
    PublicIdentityId OwnerIdentityId,
    PublicIdentityId PeerId,
    IdentityVerificationStatus Status,
    bool NeedsApproval,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
