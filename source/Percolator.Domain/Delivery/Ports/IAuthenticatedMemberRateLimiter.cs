namespace Percolator.Domain.Delivery.Ports;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Identities;

public interface IAuthenticatedMemberRateLimiter
{
    Task<bool> TryConsumeAsync(PublicIdentityId memberIdentityId, string operation, CancellationToken ct = default);
}
