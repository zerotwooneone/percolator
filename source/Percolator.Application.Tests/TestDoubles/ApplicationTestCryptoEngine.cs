using System.Security.Cryptography;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class ApplicationTestCryptoEngine : ICryptoEngine
{
    private byte _keyPairCounter = 1;
    public bool ShouldFailDecryption { get; set; } = false;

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
        // Simple mock encryption: tag (16 bytes) + plaintext
        var result = new byte[16 + plaintext.Length];
        ComputeMockTag(associatedData, result.AsSpan(0, 16));
        plaintext.CopyTo(result.AsSpan(16));
        return result;
    }

    public byte[] DecryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData)
    {
        if (ShouldFailDecryption)
        {
            throw new CryptographicException("Authentication tag mismatch.");
        }

        if (ciphertext.Length < 16)
        {
            throw new CryptographicException("Ciphertext too short.");
        }

        Span<byte> expectedTag = stackalloc byte[16];
        ComputeMockTag(associatedData, expectedTag);

        if (!ciphertext[..16].SequenceEqual(expectedTag))
        {
            throw new CryptographicException("Authentication tag mismatch.");
        }

        // Return the plaintext payload after the 16-byte tag
        return ciphertext[16..].ToArray();
    }

    // Mock tag derivation binds the FULL associated data, matching real AES-GCM semantics:
    // the first 16 bytes overwrite the 0xAA fill, any additional 16-byte chunks are XOR-folded
    // in. Truncating at 16 bytes would let trailing AAD bytes (e.g. the epoch suffix of the
    // 20-byte group-roster AAD) change without failing authentication.
    private static void ComputeMockTag(ReadOnlySpan<byte> associatedData, Span<byte> tag)
    {
        tag.Fill(0xAA);
        if (associatedData.IsEmpty)
        {
            return;
        }

        associatedData[..Math.Min(16, associatedData.Length)].CopyTo(tag);

        var offset = 16;
        while (offset < associatedData.Length)
        {
            var chunkLength = Math.Min(16, associatedData.Length - offset);
            for (var i = 0; i < chunkLength; i++)
            {
                tag[i] ^= associatedData[offset + i];
            }

            offset += chunkLength;
        }
    }

    public bool VerifyEd25519Signature(IdentityKey publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        return true;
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
