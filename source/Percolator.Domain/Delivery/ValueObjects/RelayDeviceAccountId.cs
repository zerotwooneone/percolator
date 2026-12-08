using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Signal-exact account-device address: the account ACI (<see cref="PublicIdentityId"/>)
/// combined with the per-account <see cref="DeviceId"/>. Relay mailboxes, hosted pre-key
/// bundles, and queued envelopes are keyed by this composite.
/// </summary>
public readonly record struct RelayDeviceAccountId(PublicIdentityId OwnerIdentityId, DeviceId DeviceId)
{
    public bool IsValid => OwnerIdentityId.IsValid && DeviceId.IsValid;

    public override string ToString() => $"{OwnerIdentityId}:{DeviceId.Value}";
}
