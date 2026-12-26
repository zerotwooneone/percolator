using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Delivery;

/// <summary>
/// No-op <see cref="IPreKeyMaintenanceService"/> registered until DRAIN-10 ships
/// <c>PreKeyMaintenanceService</c>. Keeps the drain path composable; the OPK-consumed
/// trigger is a no-op so prekey top-up simply does not run yet.
/// </summary>
public sealed class NullPreKeyMaintenanceService : IPreKeyMaintenanceService
{
    public void NotifyOneTimePreKeyConsumed(MailboxDrainTarget target) { }

    public Task EvaluateAsync(MailboxDrainTarget target, bool forced, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task<DomainResult<PersonaPreKeyStateReadModel>> GetLocalPreKeyStateAsync(PublicIdentityId ownerId, DeviceId deviceId, CancellationToken ct = default)
        => Task.FromResult(DomainResult<PersonaPreKeyStateReadModel>.Failure(
            new DomainError("NOT_IMPLEMENTED", "Pre-key maintenance is not active.")));

    public Task<DomainResult> ForceRotateSignedPreKeyAsync(PublicIdentityId ownerId, DeviceId deviceId, CancellationToken ct = default)
        => Task.FromResult(DomainResult.Failure(
            new DomainError("NOT_IMPLEMENTED", "Pre-key maintenance is not active.")));

    public Task<DomainResult> ReplenishOneTimePreKeysAsync(PublicIdentityId ownerId, DeviceId deviceId, uint count, CancellationToken ct = default)
        => Task.FromResult(DomainResult.Failure(
            new DomainError("NOT_IMPLEMENTED", "Pre-key maintenance is not active.")));
}
