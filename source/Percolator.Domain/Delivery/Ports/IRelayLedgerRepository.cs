using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.Ports;

public interface IRelayLedgerRepository
{
    Task<RelayGroupLedger?> GetByChannelIdAsync(ChannelId channelId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RelayGroupLedger>> GetAllForRelayAsync(PublicIdentityId relayIdentityId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Commits the ledger head and member sets. Ledger epochs are strictly advancing —
    /// implementations guard the head-row write on monotonicity, so a stale or racing
    /// commit surfaces a failure with code <see cref="DomainErrorCodes.EpochConflict"/>
    /// (retriable — re-read the head and retry) rather than a provider exception or a
    /// silent lost update.
    /// </summary>
    Task<DomainResult> SaveAsync(RelayGroupLedger ledger, CancellationToken cancellationToken = default);
}
