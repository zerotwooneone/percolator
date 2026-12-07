using System.Security.Cryptography;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

public sealed class ChatTestCryptoEngine : ICryptoEngine
{
    private byte _keyPairCounter = 1;

    public (ChainKey NextChainKey, MessageKey DerivedMessageKey) StepRatchet(ChainKey currentChainKey)
    {
        Span<byte> nextChainBytes = stackalloc byte[32];
        Span<byte> messageKeyBytes = stackalloc byte[32];
        Span<byte> buffer = stackalloc byte[33];
        currentChainKey.Span.CopyTo(buffer);
        buffer[32] = 0x01;
        SHA256.HashData(buffer, nextChainBytes);
        buffer[32] = 0x02;
        SHA256.HashData(buffer, messageKeyBytes);
        return (ChainKey.FromSpan(nextChainBytes), MessageKey.FromSpan(messageKeyBytes));
    }

    public (ChainKey NextRootKey, ChainKey DerivedChainKey) KdfRk(ChainKey currentRootKey, SharedSecret dhSecret)
    {
        Span<byte> nextRootBytes = stackalloc byte[32];
        Span<byte> chainKeyBytes = stackalloc byte[32];
        Span<byte> buffer = stackalloc byte[65];
        currentRootKey.Span.CopyTo(buffer);
        dhSecret.Span.CopyTo(buffer[32..]);
        buffer[64] = 0x10;
        SHA256.HashData(buffer, nextRootBytes);
        buffer[64] = 0x20;
        SHA256.HashData(buffer, chainKeyBytes);
        return (ChainKey.FromSpan(nextRootBytes), ChainKey.FromSpan(chainKeyBytes));
    }

    public (EphemeralPrivateKey PrivateKey, DhPublicKey PublicKey) GenerateEphemeralKeyPair()
    {
        byte val = _keyPairCounter++;
        Span<byte> priv = stackalloc byte[32];
        Span<byte> pub = stackalloc byte[32];
        priv.Fill(val);
        pub.Fill((byte)(val + 100));
        return (EphemeralPrivateKey.FromSpan(priv), DhPublicKey.FromSpan(pub));
    }

    public SharedSecret ComputeDiffieHellman(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> publicKey)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(privateKey, hash);
        return SharedSecret.FromSpan(hash);
    }

    public SharedSecret DerivePqxdhMasterSecret(
        ReadOnlySpan<byte> dh1,
        ReadOnlySpan<byte> dh2,
        ReadOnlySpan<byte> dh3,
        ReadOnlySpan<byte> dh4,
        ReadOnlySpan<byte> pqSharedSecret)
    {
        Span<byte> hash = stackalloc byte[32];
        Span<byte> buffer = stackalloc byte[dh1.Length + dh2.Length + dh3.Length + dh4.Length + pqSharedSecret.Length];
        var offset = 0;
        dh1.CopyTo(buffer[offset..]); offset += dh1.Length;
        dh2.CopyTo(buffer[offset..]); offset += dh2.Length;
        dh3.CopyTo(buffer[offset..]); offset += dh3.Length;
        dh4.CopyTo(buffer[offset..]); offset += dh4.Length;
        pqSharedSecret.CopyTo(buffer[offset..]);
        SHA256.HashData(buffer, hash);
        return SharedSecret.FromSpan(hash);
    }

    public (PqPreKeyPrivateBytes PrivateKey, PqPreKeyPublicBytes PublicKey) GeneratePqPreKeyPair()
    {
        byte seed = _keyPairCounter++;
        var priv = new byte[1569];
        var pub = new byte[1569];
        priv.AsSpan().Fill(seed);
        // Public key bytes double as the fake KEM ciphertext; the '+100' offset makes
        // decapsulation with a wrong private key detectable while pairing correctly
        // generated keys.
        pub.AsSpan().Fill((byte)(seed + 100));
        return (PqPreKeyPrivateBytes.FromBytesOwned(priv), PqPreKeyPublicBytes.FromBytesOwned(pub));
    }

    public (PqKemCiphertextBytes Ciphertext, PqSharedSecretBytes SharedSecret) PqKemEncapsulate(PqPreKeyPublicBytes publicKey)
    {
        // Fake KEM: ciphertext is a copy of the public key; the shared secret is a
        // hash of it, so both sides derive the same secret for a correct key pair.
        var ct = publicKey.Span.ToArray();
        var secret = SHA256.HashData(ct);
        return (
            PqKemCiphertextBytes.FromBytesOwned(ct),
            PqSharedSecretBytes.FromBytesOwned(secret));
    }

    public PqSharedSecretBytes PqKemDecapsulate(PqPreKeyPrivateBytes privateKey, PqKemCiphertextBytes ciphertext)
    {
        // Fake decapsulation: the ciphertext IS the public key bytes; validate the
        // pairing (pub = priv + 100) before deriving the shared secret. A wrong
        // private key produces a different secret (implicit rejection).
        var ctBytes = ciphertext.Span;
        var adjusted = ctBytes.ToArray();
        var seed = privateKey.Span[0];
        if (ctBytes[0] != (byte)(seed + 100))
        {
            adjusted[0] ^= 0xFF;
        }

        var secret = SHA256.HashData(adjusted);
        return PqSharedSecretBytes.FromBytesOwned(secret);
    }

    public byte[] EncryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        var result = new byte[16 + plaintext.Length];
        plaintext.CopyTo(result.AsSpan(16));
        return result;
    }

    public byte[] DecryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData)
    {
        if (ciphertext.Length < 16) return [];
        return ciphertext[16..].ToArray();
    }

    public bool VerifyEd25519Signature(IdentityKey publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        return true;
    }

    public byte[] SignEd25519(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message)
    {
        return new byte[64];
    }

    public byte[] HkdfSha256(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, int outputLength)
    {
        var output = new byte[outputLength];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, output, salt, info);
        return output;
    }
}
