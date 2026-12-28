using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Domain.Delivery.Ports;

/// <summary>
/// Persistence port for storing and querying relay-hosted encrypted profile slots.
/// </summary>
public interface IRelayProfileRepository
{
    ValueTask<RelayHostedProfileSlot?> GetSlotAsync(BlindedProfileLocator locator, CancellationToken ct = default);
    ValueTask<DomainResult> SaveSlotAsync(RelayHostedProfileSlot slot, CancellationToken ct = default);
    ValueTask<DomainResult> DeleteSlotAsync(BlindedProfileLocator locator, ProfileWriteToken writeToken, CancellationToken ct = default);

    /// <summary>
    /// Deletes profile slots expiring at or before <paramref name="cutoffUtc"/>.
    /// Provider implementations batch internally; returns the total number of slots purged.
    /// </summary>
    ValueTask<int> PruneExpiredAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default);
}
