namespace Percolator.Domain.Delivery.Ports;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Identities;

public interface IPendingMailboxRegistrationRepository
{
    Task<PendingMailboxRegistration?> GetByApplicantIdentityIdAsync(
        PublicIdentityId applicantIdentityId,
        CancellationToken ct = default);

    Task<IReadOnlyList<PendingMailboxRegistration>> GetPendingByRelayIdAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);

    Task<int> CountPendingByRelayIdAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);

    Task<int> PruneStalePendingRegistrationsAsync(
        PublicIdentityId relayIdentityId,
        DateTimeOffset requestedBeforeUtc,
        CancellationToken ct = default);

    Task SaveAsync(
        PendingMailboxRegistration registration,
        CancellationToken ct = default);

    Task UpdateStatusAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId applicantIdentityId,
        RegistrationModerationStatus status,
        CancellationToken ct = default);

    /// <summary>Removes all moderation rows for the applicant. Called on account deletion
    /// so a deleted identity cannot leave stale pending/approved registration records.</summary>
    Task DeleteByApplicantAsync(
        PublicIdentityId applicantIdentityId,
        CancellationToken ct = default);
}
