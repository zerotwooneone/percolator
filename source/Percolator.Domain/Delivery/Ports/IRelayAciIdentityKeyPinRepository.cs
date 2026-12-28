using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Domain.Delivery.Ports;

/// <summary>
/// Persistence port for blind trust-on-first-use pins binding an ACI to the Ed25519
/// identity key that first proved possession during credential issuance. Pins carry no
/// mailbox linkage: the store must not join ACI pins to routing tokens or mailboxes.
/// </summary>
public interface IRelayAciIdentityKeyPinRepository
{
    /// <summary>
    /// Returns the identity key pinned for <paramref name="aci"/>, or <c>null</c> when the
    /// ACI has never been seen (first sight).
    /// </summary>
    ValueTask<IdentityKey?> GetPinnedKeyAsync(PublicIdentityId aci, CancellationToken ct = default);

    /// <summary>
    /// Inserts the pin when absent. Returns <c>true</c> when this call created the pin;
    /// <c>false</c> when a pin already existed — i.e. this call lost a concurrent
    /// first-sight race and the caller must re-read <see cref="GetPinnedKeyAsync"/>.
    /// </summary>
    ValueTask<bool> TryPinAsync(
        PublicIdentityId aci,
        IdentityKey identityKey,
        DateTimeOffset pinnedAtUtc,
        CancellationToken ct = default);
}
