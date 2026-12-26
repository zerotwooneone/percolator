namespace Percolator.Application.Delivery.Ports;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

public sealed record PersonaPreKeyStateReadModel(
    IdentityKey IdentityPublicKey,
    DhPublicKey? CurrentSignedPreKeyPublic,
    int CurrentSignedPreKeyId,
    int AvailableOneTimePreKeyCount,
    int AvailablePqOneTimePreKeyCount,
    int CurrentPqSignedPreKeyId);

/// <summary>
/// Hosted pre-key maintenance trigger for drained mailboxes. The drain service fires
/// <see cref="NotifyOneTimePreKeyConsumed"/> after a handshake consumed a one-time
/// pre-key; DRAIN-10 supplies the real implementation (<c>PreKeyMaintenanceService</c>)
/// and replaces the null registration.
/// </summary>
public interface IPreKeyMaintenanceService
{
    /// <summary>Schedules an immediate forced evaluation for <paramref name="target"/>. Fire-and-forget.</summary>
    void NotifyOneTimePreKeyConsumed(MailboxDrainTarget target);

    /// <summary>Runs the throttled status check / signed-prekey rotation / OPK top-up for a drain target.</summary>
    Task EvaluateAsync(MailboxDrainTarget target, bool forced, CancellationToken ct = default);

    /// <summary>Reads the local pre-key material state for inspector surfaces.</summary>
    Task<DomainResult<PersonaPreKeyStateReadModel>> GetLocalPreKeyStateAsync(PublicIdentityId ownerId, DeviceId deviceId, CancellationToken ct = default);

    /// <summary>Immediately rotates the signed pre-key (X25519 + PQ last-resort) and republishes bundles on every enabled relay.</summary>
    Task<DomainResult> ForceRotateSignedPreKeyAsync(PublicIdentityId ownerId, DeviceId deviceId, CancellationToken ct = default);

    /// <summary>Tops up one-time pre-keys: publishes <paramref name="count"/> new OPKs on enabled relays, or stores them locally when unlinked.</summary>
    Task<DomainResult> ReplenishOneTimePreKeysAsync(PublicIdentityId ownerId, DeviceId deviceId, uint count, CancellationToken ct = default);
}
