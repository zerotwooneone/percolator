using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Sessions;

/// <summary>
/// On-demand pairwise session establishment for group co-members (session-flow §8.1):
/// no contact-approval ceremony is required between members of the same group. Shared by
/// the group-key distribution and group lifecycle services so the session-check → bundle-fetch
/// → handshake sequence exists exactly once.
/// </summary>
public static class PairwiseSessionEstablishment
{
    public static async Task<DomainResult> EnsureSessionAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        RelayEndpoint relayEndpoint,
        IRatchetSessionRepository ratchetSessionRepo,
        IPreKeyBundleProvider preKeyBundleProvider,
        IHandshakeService handshakeService,
        CancellationToken ct)
    {
        var session = await ratchetSessionRepo.GetSessionAsync(ownerId, remotePeerId, remoteDeviceId, ct).ConfigureAwait(false);
        if (session is not null)
        {
            return DomainResult.Success();
        }

        var bundleResult = await preKeyBundleProvider.FetchConsumableBundleAsync(
            ownerId, remotePeerId, remoteDeviceId, relayEndpoint, ct).ConfigureAwait(false);
        if (bundleResult.IsFailure)
        {
            return DomainResult.Failure(bundleResult.Error);
        }

        var handshakeResult = await handshakeService.InitiateHandshakeAsync(
            ownerId,
            ownerDeviceId,
            remotePeerId,
            relayEndpoint,
            bundleResult.Value,
            ct: ct).ConfigureAwait(false);

        return handshakeResult.IsFailure ? DomainResult.Failure(handshakeResult.Error) : DomainResult.Success();
    }

    /// <summary>
    /// Resolves the recipient devices for fan-out to a peer: every device registered on the
    /// peer's contact record, falling back to the primary device only when no contact exists
    /// yet (e.g. on-demand group co-members before any contact ceremony).
    /// </summary>
    public static async Task<IReadOnlyList<DeviceId>> ResolveRecipientDevicesAsync(
        IPeerContactRepository peerContactRepository,
        PublicIdentityId ownerId,
        PublicIdentityId remotePeerId,
        CancellationToken ct)
    {
        var contact = await peerContactRepository.GetByPeerIdAsync(ownerId, remotePeerId, ct).ConfigureAwait(false);
        if (contact is null || contact.RegisteredDevices.Count == 0)
        {
            return [DeviceId.Primary];
        }

        return contact.RegisteredDevices.ToArray();
    }
}
