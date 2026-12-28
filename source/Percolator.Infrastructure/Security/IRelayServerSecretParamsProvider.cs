namespace Percolator.Infrastructure.Security;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Relay-host port for the zkgroup <c>ServerSecretParams</c> of the hosted relay
/// identity. Supplied by the composition root — SQLite-backed on embedded nodes,
/// config-file backed on Postgres relay deployments (§3.2: root secrets never live
/// in the operational database).
/// </summary>
public interface IRelayServerSecretParamsProvider
{
    Task<ServerSecretParamsBytes> GetOrCreateAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);
}
