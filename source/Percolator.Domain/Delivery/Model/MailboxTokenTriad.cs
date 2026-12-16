using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.Model;

/// <summary>
/// Token triad required for authenticated mailbox access against a relay.
/// Combines the account-device address with the account-wide 16-byte delivery UAK
/// and the per-device drain capability.
/// </summary>
public sealed record MailboxTokenTriad(
    PublicIdentityId OwnerIdentityId,
    DeviceId DeviceId,
    DeliveryToken DeliveryToken,
    DrainToken DrainToken,
    RegistrationId RegistrationId);
