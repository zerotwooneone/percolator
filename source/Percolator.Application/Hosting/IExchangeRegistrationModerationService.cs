namespace Percolator.Application.Hosting;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;

public interface IExchangeRegistrationModerationService
{
    Task<IReadOnlyList<PendingMailboxRegistration>> GetPendingRegistrationsAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);

    Task<DomainResult> ApproveAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId applicantIdentityId,
        CancellationToken ct = default);

    Task<DomainResult> RejectAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId applicantIdentityId,
        CancellationToken ct = default);

    Task<DomainResult> BlockAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId applicantIdentityId,
        CancellationToken ct = default);
}
