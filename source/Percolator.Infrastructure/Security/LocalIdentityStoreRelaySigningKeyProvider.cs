namespace Percolator.Infrastructure.Security;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Thin delegating <see cref="IRelaySigningKeyProvider"/> over the full
/// <see cref="ILocalIdentityKeyStore"/>. Provider-agnostic — usable by Sqlite
/// compositions, <c>TestRelayServer</c>, and <c>SimulatedRelayHost</c> alike.
/// </summary>
public sealed class LocalIdentityStoreRelaySigningKeyProvider : IRelaySigningKeyProvider
{
    private readonly ILocalIdentityKeyStore _inner;

    public LocalIdentityStoreRelaySigningKeyProvider(ILocalIdentityKeyStore inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public Task<IdentityKey?> GetSigningPublicKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
        _inner.GetIdentityPublicKeyAsync(relayIdentityId, ct);

    public Task<EphemeralPrivateKey?> GetSigningPrivateKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
        _inner.GetIdentityPrivateKeyAsync(relayIdentityId, ct);
}
