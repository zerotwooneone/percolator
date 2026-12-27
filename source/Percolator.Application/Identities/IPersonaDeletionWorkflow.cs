namespace Percolator.Application.Identities;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;

/// <summary>
/// Atomic persona teardown: unlinks relay mailboxes (remote account deletion or local
/// purge), then shreds every row scoped to the persona in a single DB transaction.
/// </summary>
public interface IPersonaDeletionWorkflow
{
    Task<DomainResult> DeletePersonaAsync(
        PublicIdentityId personaId,
        bool deleteRemoteRelayAccounts = true,
        CancellationToken ct = default);
}
