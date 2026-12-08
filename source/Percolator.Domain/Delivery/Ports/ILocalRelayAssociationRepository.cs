namespace Percolator.Domain.Delivery.Ports;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Identities;

public interface ILocalRelayAssociationRepository
{
    Task<bool> IsAuthorizedAsync(PublicIdentityId applicantIdentityId, CancellationToken ct = default);
    Task AuthorizeAsync(PublicIdentityId relayIdentityId, PublicIdentityId applicantIdentityId, CancellationToken ct = default);
}
