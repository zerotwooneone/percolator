namespace Percolator.Infrastructure.Security;

using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;
using Signal.Interop;

/// <summary>
/// <see cref="IRelaySigningKeyProvider"/> over deployment-supplied key files
/// (<see cref="RelaySecretsOptions"/>). Loads once at construction: derives the
/// relay identity from the public key and proves pub/priv consistency by
/// round-tripping an Ed25519 signature over a fixed probe (the vendored
/// <c>Signal.Interop</c> exposes no sk→pk derivation, so both files are required
/// and a mismatched pair fails here, before the host binds).
/// </summary>
public sealed class ConfigFileRelaySigningKeyProvider : IRelaySigningKeyProvider, IDisposable
{
    private static readonly byte[] ProbeMessage = "percolator-relay-key-probe"u8.ToArray();

    private readonly PublicIdentityId _relayIdentityId;
    private readonly IdentityKey _publicKey;
    private readonly EphemeralPrivateKey _privateKey;

    public ConfigFileRelaySigningKeyProvider(RelaySecretsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Read buffers hold secret material — zeroize each after the VO copies it
        // (FromSpan defensively copies; §3.2 read-buffer zeroization contract).
        var privateKeyBytes = RelaySecretsOptions.ReadSecretFile(
            options.SigningPrivateKeyFile, RelaySecretsOptions.Ed25519KeyLength,
            RelaySecretsOptions.Ed25519KeyLength, nameof(RelaySecretsOptions.SigningPrivateKeyFile));
        try
        {
            _privateKey = EphemeralPrivateKey.FromSpan(privateKeyBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKeyBytes);
        }

        var publicKeyBytes = RelaySecretsOptions.ReadSecretFile(
            options.SigningPublicKeyFile, RelaySecretsOptions.Ed25519KeyLength,
            RelaySecretsOptions.Ed25519KeyLength, nameof(RelaySecretsOptions.SigningPublicKeyFile));
        try
        {
            _publicKey = IdentityKey.FromSpan(publicKeyBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(publicKeyBytes);
        }

        _relayIdentityId = RelayRegistration.DeriveRelayIdentityId(_publicKey);

        try
        {
            Span<byte> signature = stackalloc byte[64];
            SignalCrypto.Ed25519Sign(_privateKey.Span, ProbeMessage, signature);
            if (!SignalCrypto.Ed25519Verify(_publicKey.Span, ProbeMessage, signature))
            {
                throw new InvalidOperationException(
                    "Relay signing key pair is inconsistent: the public key does not verify a " +
                    "signature produced by the private key file.");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public Task<IdentityKey?> GetSigningPublicKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
        Task.FromResult(relayIdentityId == _relayIdentityId ? _publicKey : null);

    /// <inheritdoc/>
    public Task<EphemeralPrivateKey?> GetSigningPrivateKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
        Task.FromResult(relayIdentityId == _relayIdentityId
            ? EphemeralPrivateKey.FromSpan(_privateKey.Span)
            : null);

    /// <summary>Zeroizes the cached private key copy.</summary>
    public void Dispose() => _privateKey.Dispose();
}
