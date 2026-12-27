namespace Percolator.Application.Connections;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// User-facing key-verification actions: acknowledging a rotated safety number and
/// toggling out-of-band verification. Wraps <see cref="IPeerIdentityKeyPinStore"/> and
/// publishes <see cref="Percolator.Application.Connections.Events.PeerVerificationChangedEvent"/>.
/// </summary>
public interface IPeerVerificationWorkflow
{
    Task<DomainResult> AcknowledgeKeyChangeAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        IdentityKey expectedKey,
        CancellationToken ct = default);

    Task<DomainResult> SetVerificationStatusAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        IdentityKey expectedKey,
        IdentityVerificationStatus status,
        CancellationToken ct = default);
}
