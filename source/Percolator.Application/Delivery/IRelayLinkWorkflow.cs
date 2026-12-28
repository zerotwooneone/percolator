namespace Percolator.Application.Delivery;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Canonical relay-link bootstrap: registers the remote relay (TLS/gRPC proof-of-possession
/// probe for unknown endpoints, TOFU-pinned signing key), links the local identity to it,
/// provisions the mailbox, and publishes the initial pre-key bundle — the same sequence a
/// real client executes when adding an exchange.
/// </summary>
public interface IRelayLinkWorkflow
{
    /// <param name="expectedRelaySigningKey">
    /// When non-null (e.g. the relay key asserted by a peer invitation), the relay's
    /// proved signing key must equal it — checked before any mailbox registration,
    /// pre-key upload, or profile publish reaches the relay. Mismatch fails closed
    /// with <c>RELAY_SIGNING_KEY_MISMATCH</c>.
    /// </param>
    Task<DomainResult<RelayDirectoryEntry>> LinkAndBootstrapRemoteRelayAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        RelayEndpoint endpoint,
        uint initialOneTimePreKeyCount = 20u,
        IdentityKey? expectedRelaySigningKey = null,
        CancellationToken ct = default);
}
