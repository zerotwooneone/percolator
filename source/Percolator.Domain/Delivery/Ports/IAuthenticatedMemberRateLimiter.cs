namespace Percolator.Domain.Delivery.Ports;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Identities;

public interface IAuthenticatedMemberRateLimiter
{
    /// <param name="cost">Permit units consumed — byte cost for byte-budgeted
    /// operations (e.g. inbound-envelope bytes), 1 for request-counted ones.</param>
    Task<bool> TryConsumeAsync(PublicIdentityId memberIdentityId, string operation, long cost = 1, CancellationToken ct = default);
}
