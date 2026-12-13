using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.FileTransfer.Ports;

public interface IRelayTransferCredentialClient
{
    Task<DomainResult<RelayTransferCredential>> GetTransferCredentialAsync(
        RelayEndpoint relayEndpoint,
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default);
}
