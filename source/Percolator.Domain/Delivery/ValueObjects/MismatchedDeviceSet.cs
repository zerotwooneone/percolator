using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Atomic multi-device mismatch description returned when a sender's device map disagrees
/// with the relay's registered device set for a target account.
/// <see cref="MissingDevices"/> are registered on the relay but omitted by the sender,
/// <see cref="ExtraDevices"/> were sent by the sender but are not registered on the relay, and
/// <see cref="StaleDevices"/> have a <see cref="RegistrationId"/> mismatch.
/// The relay fails the enqueue atomically (zero partial writes) so the sender can reconcile
/// and retry without duplicates.
/// </summary>
public sealed record MismatchedDeviceSet(
    PublicIdentityId TargetIdentityId,
    IReadOnlyList<DeviceId> MissingDevices,
    IReadOnlyList<DeviceId> ExtraDevices,
    IReadOnlyList<DeviceId> StaleDevices);
