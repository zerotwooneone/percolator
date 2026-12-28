using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Domain.Delivery.Ports;

/// <summary>
/// Port for persisting and retrieving relay-hosted pre-key bundles per account-device
/// (<see cref="RelayDeviceAccountId"/>). Signal-exact: bundles are keyed by the owning
/// account ACI and device.
/// </summary>
public interface IRelayPreKeyRepository
{
    Task<RelayHostedPreKeyBundle?> GetAsync(
        RelayDeviceAccountId account,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RelayHostedPreKeyBundle>> GetAllForAccountAsync(
        Percolator.Domain.Identities.PublicIdentityId ownerIdentityId,
        CancellationToken cancellationToken = default);

    Task<bool> HasActivePreKeyAsync(
        RelayDeviceAccountId account,
        CancellationToken cancellationToken = default);

    Task SaveAsync(RelayHostedPreKeyBundle bundle, CancellationToken cancellationToken = default);

    Task DeleteAsync(
        RelayDeviceAccountId account,
        CancellationToken cancellationToken = default);

    Task<Percolator.Domain.Identities.ValueObjects.PreKeyBundle?> ConsumePreKeyBundleAsync(
        RelayDeviceAccountId account,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes hosted pre-key directory entries last updated at or before <paramref name="cutoffUtc"/>.
    /// Provider implementations batch internally; returns the total number of entries purged.
    /// </summary>
    Task<int> PruneExpiredAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns <c>true</c> when any hosted pre-key bundle on this relay publishes the given
    /// identity key. Implementations must resolve server-side (EXISTS), never by loading rows.
    /// </summary>
    Task<bool> IsIdentityKeyHostedAsync(
        Percolator.Domain.Identities.ValueObjects.IdentityKey identityKey,
        CancellationToken cancellationToken = default);
}
