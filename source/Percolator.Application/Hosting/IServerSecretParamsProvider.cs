namespace Percolator.Application.Hosting;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Identities;
using Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Application-side port for the hosted relay's zkgroup <c>ServerSecretParams</c>.
/// Mirrors the infrastructure provider surface so the shared
/// <see cref="ResolveRelayIdentityStep"/> — which cannot reference
/// <c>Percolator.Infrastructure</c> — can eagerly load and validate the params
/// before any socket binds. Supplied by the composition root.
/// </summary>
public interface IServerSecretParamsProvider
{
    Task<ServerSecretParamsBytes> GetOrCreateAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);
}
