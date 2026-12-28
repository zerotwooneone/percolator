namespace Percolator.Infrastructure.Postgres.Tests.TestSupport;

using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Security;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Test double for <see cref="IRelayServerSecretParamsProvider"/> — a canned
/// ServerSecretParams blob held in memory (no zkgroup roundtrip; composition
/// tests only need resolution, not real params).
/// </summary>
public sealed class InMemoryRelayServerSecretParamsProvider : IRelayServerSecretParamsProvider
{
    private readonly ServerSecretParamsBytes _params =
        ServerSecretParamsBytes.FromSpan(RandomNumberGenerator.GetBytes(64));

    public Task<ServerSecretParamsBytes> GetOrCreateAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
        Task.FromResult(_params);
}
