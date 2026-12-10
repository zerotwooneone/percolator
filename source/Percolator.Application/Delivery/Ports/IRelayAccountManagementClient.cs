using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Delivery.Ports;

/// <summary>
/// Authenticated device/account lifecycle operations against a sovereign relay
/// (Signal's /v1/devices analogues). All operations authenticate via per-device
/// (owner_identity_id, device_id, drain_token) over TLS; account deletion additionally
/// requires an account-IK XEd25519 proof-of-possession.
/// Implemented by Infrastructure in PROTO-INFRA-01.
/// </summary>
public interface IRelayAccountManagementClient
{
    /// <summary>
    /// Primary device mints a short-lived single-use provisioning code for linking a new device.
    /// </summary>
    Task<DomainResult<string>> GetDeviceProvisioningCodeAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId primaryAccount,
        DrainToken primaryDrainToken,
        CancellationToken ct = default);

    /// <summary>
    /// Links a new device to the account using the provisioning code. The new device supplies
    /// its own freshly generated registration id and drain token.
    /// </summary>
    Task<DomainResult> LinkDeviceAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerId,
        string provisioningCode,
        DeviceId newDeviceId,
        RegistrationId newRegistrationId,
        DrainToken newDrainToken,
        CancellationToken ct = default);

    /// <summary>
    /// Unlinks a device. The primary device may unlink any device; a secondary device may
    /// unlink only itself.
    /// </summary>
    Task<DomainResult> UnlinkDeviceAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId callerAccount,
        DrainToken callerDrainToken,
        DeviceId targetDeviceId,
        CancellationToken ct = default);

    /// <summary>Lists every device currently registered on the account.</summary>
    Task<DomainResult<IReadOnlyList<(DeviceId DeviceId, RegistrationId RegistrationId)>>> ListDevicesAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId callerAccount,
        DrainToken callerDrainToken,
        CancellationToken ct = default);

    /// <summary>
    /// Deletes the account and all of its device mailboxes. Requires the primary device's
    /// drain token plus a 64-byte account-IK XEd25519 proof-of-possession signature over
    /// "Percolator.DeleteAccount" || owner_identity_id(16) || timestamp_unix_seconds(be64).
    /// </summary>
    Task<DomainResult> DeleteAccountAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId primaryAccount,
        DrainToken primaryDrainToken,
        ulong timestampUnixSeconds,
        ReadOnlyMemory<byte> ikProofSignature64,
        CancellationToken ct = default);
}
