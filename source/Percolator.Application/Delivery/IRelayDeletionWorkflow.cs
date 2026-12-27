namespace Percolator.Application.Delivery;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;

/// <summary>
/// Atomic relay teardown: unlinks a persona from an exchange (mailbox purge or remote
/// account deletion) or removes an entire exchange registration from the vault.
/// </summary>
public interface IRelayDeletionWorkflow
{
    Task<DomainResult> UnlinkPersonaFromRelayAsync(
        PublicIdentityId personaId,
        PublicIdentityId relayIdentityId,
        bool purgeOrDeleteMailbox,
        CancellationToken ct = default);

    Task<DomainResult> DeleteExchangeRegistrationAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default);
}
