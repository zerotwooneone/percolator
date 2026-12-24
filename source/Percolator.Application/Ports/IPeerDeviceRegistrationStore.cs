using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

/// <summary>
/// Per-device registration state for remote peers, keyed by (peer account, relay, device).
/// Tracks each peer device's relay <see cref="RegistrationId"/> (observed from pre-key
/// bundles) and the explicit device-set membership learned from mismatch healing — the
/// relay is the authoritative source of a peer's device set, so devices evicted from the
/// relay (<c>Extra</c>) or newly registered (<c>Missing</c>) are reconciled here instead
/// of on <c>PeerContact</c> (Domain is immutable from this layer). Registration ids are
/// per-relay: the same peer device has a distinct <see cref="RegistrationId"/> on each
/// relay, so device-map entries are scoped by <see cref="RelayEndpoint"/>.
/// </summary>
public interface IPeerDeviceRegistrationStore
{
    /// <summary>
    /// Records (or updates) the registration id for a peer device on the given relay,
    /// marking the device as a known member of the peer's device set on that relay.
    /// </summary>
    Task UpsertAsync(
        PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        DeviceId deviceId,
        RegistrationId registrationId,
        CancellationToken ct = default);

    /// <summary>
    /// Returns the registration ids of all known devices of the peer on the given relay —
    /// the sender-side device map supplied to atomic multi-device enqueue.
    /// </summary>
    Task<IReadOnlyDictionary<DeviceId, RegistrationId>> GetDeviceMapAsync(
        PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct = default);

    /// <summary>Removes a device from the peer's known device set on the given relay (extra-device healing).</summary>
    Task RemoveAsync(
        PublicIdentityId peerId,
        RelayEndpoint relayEndpoint,
        DeviceId deviceId,
        CancellationToken ct = default);

    /// <summary>
    /// Persists or updates the peer account's verified long-term identity key (independent of
    /// 1:1 <c>PeerContact</c> so non-contact group co-members can be sealed and healed without
    /// burning pre-keys).
    /// </summary>
    Task UpsertIdentityKeyAsync(
        PublicIdentityId peerId,
        IdentityKey identityKey,
        CancellationToken ct = default);

    /// <summary>Returns the persisted long-term identity key for a peer account, or null if unknown.</summary>
    Task<IdentityKey?> GetIdentityKeyAsync(
        PublicIdentityId peerId,
        CancellationToken ct = default);
}
