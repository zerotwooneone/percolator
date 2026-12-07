using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Security.Ports;

public interface ICryptoEngine
{
    (ChainKey NextChainKey, MessageKey DerivedMessageKey) StepRatchet(ChainKey currentChainKey);
    (ChainKey NextRootKey, ChainKey DerivedChainKey) KdfRk(ChainKey currentRootKey, SharedSecret dhSecret);
    SharedSecret ComputeDiffieHellman(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> publicKey);
    (EphemeralPrivateKey PrivateKey, DhPublicKey PublicKey) GenerateEphemeralKeyPair();
    /// <summary>
    /// PQXDH master secret derivation: <c>IKM = F || DH1 || DH2 || DH3 || [DH4] || SS</c> where
    /// <c>F = 0xFF × 32</c>, then <c>HKDF-SHA512(salt = 0^64, IKM, info = "PQXDH_CURVE25519_SHA-512_CRYSTALS-KYBER-1024", len = 32)</c>.
    /// </summary>
    SharedSecret DerivePqxdhMasterSecret(ReadOnlySpan<byte> dh1, ReadOnlySpan<byte> dh2, ReadOnlySpan<byte> dh3, ReadOnlySpan<byte> dh4OrEmpty, ReadOnlySpan<byte> pqSharedSecret);

    /// <summary>Generates an ML-KEM-1024 (Kyber-1024) prekey pair (3,169-byte secret / 1,569-byte public, both 0x08-prefixed).</summary>
    (PqPreKeyPrivateBytes PrivateKey, PqPreKeyPublicBytes PublicKey) GeneratePqPreKeyPair();

    /// <summary>ML-KEM-1024 encapsulation against a public key, producing the 1,569-byte ciphertext and 32-byte shared secret.</summary>
    (PqKemCiphertextBytes Ciphertext, PqSharedSecretBytes SharedSecret) PqKemEncapsulate(PqPreKeyPublicBytes publicKey);

    /// <summary>
    /// ML-KEM-1024 decapsulation. Uses implicit rejection: a wrong key does not throw—it yields a
    /// pseudorandom shared secret that fails downstream AEAD authentication instead.
    /// </summary>
    PqSharedSecretBytes PqKemDecapsulate(PqPreKeyPrivateBytes privateKey, PqKemCiphertextBytes ciphertext);
    byte[] EncryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData);
    byte[] DecryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData);
    bool VerifyEd25519Signature(IdentityKey publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature);
    byte[] SignEd25519(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message);
    byte[] HkdfSha256(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, int outputLength);
}
