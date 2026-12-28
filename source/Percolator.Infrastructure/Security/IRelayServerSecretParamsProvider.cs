namespace Percolator.Infrastructure.Security;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Relay-host port for the persisted zkgroup <c>ServerSecretParams</c> of the hosted relay
/// identity. Implemented by the SQLite-backed provider in production; test doubles may return
/// canned parameters.
/// </summary>
public interface IRelayServerSecretParamsProvider
{
    Task<ServerSecretParamsBytes> GetOrCreateAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);
}
