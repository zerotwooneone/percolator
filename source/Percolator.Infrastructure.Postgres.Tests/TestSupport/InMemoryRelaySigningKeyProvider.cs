namespace Percolator.Infrastructure.Postgres.Tests.TestSupport;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Security;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Test double for <see cref="IRelaySigningKeyProvider"/> — one real Ed25519
/// signing pair held in memory, mirroring the config-file provider's identity
/// semantics (getters return null for any other identity).
/// </summary>
public sealed class InMemoryRelaySigningKeyProvider : IRelaySigningKeyProvider, System.IDisposable
{
    private readonly PublicIdentityId _relayIdentityId;
    private readonly EphemeralPrivateKey _privateKey;
    private readonly IdentityKey _publicKey;

    public InMemoryRelaySigningKeyProvider()
    {
        var (priv, pub) = new SignalCryptoEngine(new CryptographyOptions()).GenerateEphemeralKeyPair();
        _privateKey = priv;
        _publicKey = IdentityKey.FromSpan(pub.Span);
        _relayIdentityId = RelayRegistration.DeriveRelayIdentityId(_publicKey);
    }

    public PublicIdentityId RelayIdentityId => _relayIdentityId;

    public Task<IdentityKey?> GetSigningPublicKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
        Task.FromResult(relayIdentityId == _relayIdentityId ? _publicKey : null);

    public Task<EphemeralPrivateKey?> GetSigningPrivateKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
        Task.FromResult(relayIdentityId == _relayIdentityId ? EphemeralPrivateKey.FromSpan(_privateKey.Span) : null);

    public void Dispose() => _privateKey.Dispose();
}
