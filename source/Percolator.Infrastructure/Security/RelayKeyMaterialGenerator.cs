namespace Percolator.Infrastructure.Security;

using System;
using Signal.Interop;

/// <summary>
/// The three artifacts a fresh relay identity needs: the Ed25519 signing
/// keypair (private + public halves) and the zkgroup
/// <c>ServerSecretParams</c> blob.
/// </summary>
public sealed record RelayKeyMaterial(
    byte[] SigningPrivateKey,
    byte[] SigningPublicKey,
    byte[] ServerSecretParams);

/// <summary>
/// Generates fresh relay key material through the vendored libsignal shim.
/// Keeps <see cref="SignalCrypto"/> confined to the Infrastructure layer —
/// hosts (Relay exe, simulators) call this rather than referencing the shim
/// directly.
/// </summary>
public static class RelayKeyMaterialGenerator
{
    public const int SigningKeyLength = 32;

    public static RelayKeyMaterial Generate()
    {
        var privateKey = new byte[SigningKeyLength];
        var publicKey = new byte[SigningKeyLength];
        try
        {
            SignalCrypto.GenerateEd25519KeyPair(privateKey, publicKey);
            var serverSecretParams = new ZkgroupCryptographyService()
                .GenerateServerSecretParams().Span.ToArray();
            return new RelayKeyMaterial(privateKey, publicKey, serverSecretParams);
        }
        catch
        {
            // Never let half-generated key material escape a failed generation.
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(privateKey);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(publicKey);
            throw;
        }
    }
}
