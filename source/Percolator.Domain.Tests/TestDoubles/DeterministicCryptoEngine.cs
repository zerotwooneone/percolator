using System.Security.Cryptography;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Tests.TestDoubles;

public sealed class DeterministicCryptoEngine : ICryptoEngine
{
    private byte _keyPairCounter = 1;
    public bool SignaturesAlwaysValid { get; set; } = true;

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
        byte privVal = privateKey.Length > 0 ? privateKey[0] : (byte)0;
        byte pubVal = publicKey.Length > 0 ? (publicKey[0] >= 100 ? (byte)(publicKey[0] - 100) : publicKey[0]) : (byte)0;
        byte valA = Math.Min(privVal, pubVal);
        byte valB = Math.Max(privVal, pubVal);
        Span<byte> combined = stackalloc byte[2];
        combined[0] = valA;
        combined[1] = valB;
        SHA256.HashData(combined, hash);
        return SharedSecret.FromSpan(hash);
    }

    public SharedSecret DerivePqxdhMasterSecret(
        ReadOnlySpan<byte> dh1,
        ReadOnlySpan<byte> dh2,
        ReadOnlySpan<byte> dh3,
        ReadOnlySpan<byte> dh4OrEmpty,
        ReadOnlySpan<byte> pqSharedSecret)
    {
        int totalLength = dh1.Length + dh2.Length + dh3.Length + (dh4OrEmpty.IsEmpty ? 0 : dh4OrEmpty.Length) + pqSharedSecret.Length;
        var buffer = new byte[totalLength];
        dh1.CopyTo(buffer);
        dh2.CopyTo(buffer.AsSpan(dh1.Length));
        dh3.CopyTo(buffer.AsSpan(dh1.Length + dh2.Length));
        var offset = dh1.Length + dh2.Length + dh3.Length;
        if (!dh4OrEmpty.IsEmpty)
        {
            dh4OrEmpty.CopyTo(buffer.AsSpan(offset));
            offset += dh4OrEmpty.Length;
        }
        pqSharedSecret.CopyTo(buffer.AsSpan(offset));

        return SharedSecret.FromSpan(SHA256.HashData(buffer));
    }

    private byte _pqKeyPairCounter = 1;

    public (PqPreKeyPrivateBytes PrivateKey, PqPreKeyPublicBytes PublicKey) GeneratePqPreKeyPair()
    {
        // Deterministic fake: private and public halves share the same seed byte so the fake
        // KEM can correlate them (mirroring real ML-KEM where the secret key determines the public key).
        byte val = _pqKeyPairCounter++;
        var priv = new byte[3169];
        priv.AsSpan().Fill(val);
        var pub = new byte[1569];
        pub.AsSpan().Fill(val);
        return (PqPreKeyPrivateBytes.FromBytesOwned(priv), PqPreKeyPublicBytes.FromBytesOwned(pub));
    }

    public (PqKemCiphertextBytes Ciphertext, PqSharedSecretBytes SharedSecret) PqKemEncapsulate(PqPreKeyPublicBytes publicKey)
    {
        // Fake KEM: ciphertext embeds the public key bytes; shared secret mixes the key seed
        // with the ciphertext so decapsulation with the matching private key yields the same
        // secret while a wrong key yields a different one (implicit-rejection fidelity).
        var ct = publicKey.ToArray();
        var ss = DeriveFakeKemSecret(publicKey.Span[0], ct);
        return (PqKemCiphertextBytes.FromBytesOwned(ct), PqSharedSecretBytes.FromBytesOwned(ss));
    }

    public PqSharedSecretBytes PqKemDecapsulate(PqPreKeyPrivateBytes privateKey, PqKemCiphertextBytes ciphertext)
    {
        var ss = DeriveFakeKemSecret(privateKey.Span[0], ciphertext.ToArray());
        return PqSharedSecretBytes.FromBytesOwned(ss);
    }

    private static byte[] DeriveFakeKemSecret(byte keySeed, byte[] ciphertext)
    {
        var input = new byte[33];
        input[0] = keySeed;
        Array.Copy(ciphertext, 0, input, 1, 32);
        return SHA256.HashData(input);
    }

    public byte[] EncryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        var result = new byte[plaintext.Length + nonce.Length];
        nonce.CopyTo(result);
        plaintext.CopyTo(result.AsSpan(nonce.Length));
        return result;
    }

    public byte[] DecryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData)
    {
        if (ciphertext.Length < nonce.Length) return [];
        return ciphertext[nonce.Length..].ToArray();
    }

    public bool VerifyEd25519Signature(IdentityKey publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        if (SignaturesAlwaysValid)
        {
            return true;
        }

        // Content-based verification when the master switch is off: signatures produced by this
        // fake's SignEd25519 (SHA256 of the message in the first 32 bytes) verify, anything else
        // (zero buffers, tampered bytes) fails — letting tests invalidate SPK and PQ signatures independently.
        if (message.IsEmpty || signature.Length < 32)
        {
            return false;
        }

        Span<byte> expected = stackalloc byte[32];
        SHA256.HashData(message, expected);
        return signature[..32].SequenceEqual(expected);
    }

    public byte[] SignEd25519(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message)
    {
        var sig = new byte[64];
        if (message.Length > 0)
        {
            SHA256.HashData(message, sig.AsSpan(0, 32));
        }
        return sig;
    }

    public byte[] HkdfSha256(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, int outputLength)
    {
        var output = new byte[outputLength];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, output, salt, info);
        return output;
    }
}
