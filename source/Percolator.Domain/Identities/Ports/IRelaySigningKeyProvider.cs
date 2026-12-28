namespace Percolator.Domain.Identities.Ports;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Narrow relay-facing slice of the local identity key store: the relay's signing
/// keypair and nothing else. Relay endpoints need signing reads only — they must
/// never see <see cref="ProfileKey"/> material or the identity mutation surface
/// (<see cref="ILocalIdentityKeyStore.SaveIdentityKeysAsync"/>,
/// <see cref="ILocalIdentityKeyStore.RotateProfileKeyAsync"/>,
/// <see cref="ILocalIdentityKeyStore.DeleteIdentityKeysAsync"/>).
/// The private key is an <see cref="EphemeralPrivateKey"/>
/// (<see cref="ISensitiveSecret"/>): implementations return a freshly owned copy per
/// call and callers must <c>Zeroize()</c> it when done, so zeroizing the returned
/// copy never destroys the provider's cached master.
/// </summary>
public interface IRelaySigningKeyProvider
{
    Task<IdentityKey?> GetSigningPublicKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default);
    Task<EphemeralPrivateKey?> GetSigningPrivateKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default);
}
