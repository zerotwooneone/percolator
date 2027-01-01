namespace Percolator.Domain.Delivery.Ports;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Identities;

public interface IAuthenticatedMemberRateLimiter
{
    /// <param name="cost">Permit units consumed — byte cost for byte-budgeted
    /// operations (e.g. inbound-envelope bytes), 1 for request-counted ones.</param>
    Task<bool> TryConsumeAsync(PublicIdentityId memberIdentityId, string operation, long cost = 1, CancellationToken ct = default);

    /// <summary>
    /// Atomically consumes <paramref name="costs"/> across multiple members: either
    /// every member's bucket is charged or none is, so a rejected multi-recipient
    /// request can never partially drain a victim's quota.
    /// </summary>
    Task<bool> TryConsumeBatchAsync(IReadOnlyDictionary<PublicIdentityId, long> costs, string operation, CancellationToken ct = default);
}
