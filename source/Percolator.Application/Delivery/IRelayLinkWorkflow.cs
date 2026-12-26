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
    Task<DomainResult<RelayDirectoryEntry>> LinkAndBootstrapRemoteRelayAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        RelayEndpoint endpoint,
        uint initialOneTimePreKeyCount = 20u,
        CancellationToken ct = default);
}
