using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

/// <summary>
/// Outbound (initiator) side of the pairwise X3DH handshake. Split from the responder so the
/// initiator carries zero <c>IAppRouter</c> dependency — breaking the handshake ↔ app-handler
/// DI cycle. Successful initiation also records the consumed bundle's remote device registration
/// so subsequent multi-device fan-out uses the relay-observed device set.
/// </summary>
public interface IHandshakeInitiator
{
    ValueTask<DomainResult<DirectRatchetSession>> InitiateHandshakeAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId,
        PreKeyBundle remoteBundle,
        AppId? initialAppId = null,
        ReadOnlyMemory<byte>? initialPayload = null,
        ChannelId? groupChannelId = null,
        CancellationToken ct = default);
}
