using Percolator.Domain.Identities.Model;

namespace Percolator.Domain.Identities.Ports;

public interface IIdentityProfileRepository
{
    Task<IdentityProfile?> GetByIdAsync(PublicIdentityId id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<IdentityProfile>> GetAllAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IdentityProfile profile, CancellationToken cancellationToken = default);
    Task DeleteAsync(PublicIdentityId id, CancellationToken cancellationToken = default);
}
