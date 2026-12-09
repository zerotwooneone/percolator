using Percolator.Application.Ingress;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

/// <summary>
/// Inbound (responder) side of the pairwise X3DH handshake. Owns initial-payload dispatch
/// through <c>IAppRouter</c> and completion of quarantined pending handshakes after contact
/// approval.
/// </summary>
public interface IHandshakeResponder
{
    ValueTask<DomainResult> ReceiveInvitationAsync(
        InboundHandshakeEnvelope envelope,
        CancellationToken ct = default);

    ValueTask<DomainResult> CompletePendingHandshakeAsync(
        PublicIdentityId recipientId,
        PublicIdentityId senderId,
        CancellationToken ct = default);
}
