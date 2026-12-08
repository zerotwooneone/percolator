using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.Model;

/// <summary>
/// Binding between a local owner identity device and a mailbox hosted on a relay.
/// Carries the per-device drain token authorizing mailbox registration/draining on that relay
/// and the device's 14-bit registration ID. During drain-token rotation,
/// <paramref name="PreviousDrainToken"/> allows graceful overlap.
/// </summary>
public sealed record RelayMailboxBinding(
    PublicIdentityId OwnerIdentityId,
    DeviceId DeviceId,
    DrainToken DrainToken,
    RegistrationId RegistrationId,
    DateTimeOffset LinkedAtUtc,
    DrainToken? PreviousDrainToken = null,
    DateTimeOffset? MailboxProvisionedUtc = null,
    RelayBindingStatus Status = RelayBindingStatus.Active);
