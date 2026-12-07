using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Security;

public sealed record X3dhInitiatorResult(
    SharedSecret MasterSecret,
    DhPublicKey EphemeralPublicKey,
    IdentityKey InitiatorIdentityKey,
    uint? OneTimePreKeyIdUsed,
    PqPreKeyId PqPreKeyIdUsed,
    PqKemCiphertextBytes PqKemCiphertext,
    EphemeralPrivateKey? EphemeralPrivateKey = null);

/// <summary>
/// Encapsulates the cryptographic rules for the PQXDH (post-quantum extended triple
/// Diffie-Hellman) key agreement protocol: classical X25519 DH1–DH4 mixed with an
/// ML-KEM-1024 shared secret. Guarantees mutual authentication, forward secrecy, and
/// harvest-now-decrypt-later resistance prior to initial Double Ratchet establishment.
/// </summary>
public static class X3dhAgreement
{
    public static DomainResult<X3dhInitiatorResult> Initiate(
        ReadOnlySpan<byte> initiatorIdentityPrivateKey,
        IdentityKey initiatorIdentityPublicKey,
        PreKeyBundle remoteBundle,
        ICryptoEngine cryptoEngine)
    {
        if (initiatorIdentityPrivateKey.IsEmpty)
        {
            return DomainResult<X3dhInitiatorResult>.Failure(
                new DomainError("INVALID_IDENTITY_KEY", "Initiator identity private key cannot be empty."));
        }

        if (remoteBundle == null)
        {
            return DomainResult<X3dhInitiatorResult>.Failure(
                new DomainError("NULL_PREKEY_BUNDLE", "Remote pre-key bundle cannot be null."));
        }

        // 1. Verify remote signed pre-key signature using remote identity key
        if (!cryptoEngine.VerifyEd25519Signature(
            remoteBundle.IdentityKey,
            remoteBundle.SignedPreKey.Span,
            remoteBundle.SignedPreKeySignature.Span))
        {
            return DomainResult<X3dhInitiatorResult>.Failure(
                new DomainError("INVALID_SIGNED_PREKEY_SIGNATURE", "Remote signed prekey signature is invalid or forged."));
        }

        // 2. Verify remote PQ pre-key signature directly over the 1,569-byte 0x08-prefixed
        //    public key (EncodeKEM(x) == x — do not double-prefix)
        if (!cryptoEngine.VerifyEd25519Signature(
            remoteBundle.IdentityKey,
            remoteBundle.PqPreKeyPublic.Span,
            remoteBundle.PqPreKeySignature.Span))
        {
            return DomainResult<X3dhInitiatorResult>.Failure(
                new DomainError("INVALID_PQ_PREKEY_SIGNATURE", "Remote PQ prekey signature is invalid or forged."));
        }

        // 3. Generate ephemeral key pair
        var (ephemeralPrivateKey, ephemeralPublicKey) = cryptoEngine.GenerateEphemeralKeyPair();

        // 4. Compute Diffie-Hellman shared secrets:
        // DH1 = DH(IK_A, SPK_B)
        using var dh1 = cryptoEngine.ComputeDiffieHellman(initiatorIdentityPrivateKey, remoteBundle.SignedPreKey.Span);

        // DH2 = DH(EK_A, IK_B)
        using var dh2 = cryptoEngine.ComputeDiffieHellman(ephemeralPrivateKey.Span, remoteBundle.IdentityKey.Span);

        // DH3 = DH(EK_A, SPK_B)
        using var dh3 = cryptoEngine.ComputeDiffieHellman(ephemeralPrivateKey.Span, remoteBundle.SignedPreKey.Span);

        // DH4 = DH(EK_A, OPK_B) [optional]
        SharedSecret? dh4 = null;
        uint? opkIdUsed = null;
        if (remoteBundle.OneTimePreKey != null)
        {
            dh4 = cryptoEngine.ComputeDiffieHellman(ephemeralPrivateKey.Span, remoteBundle.OneTimePreKey.Span);
            opkIdUsed = remoteBundle.OneTimePreKeyId;
        }

        using var dh4Disposable = dh4;
        ReadOnlySpan<byte> dh4Span = dh4 != null ? dh4.Span : default;

        // 5. ML-KEM-1024 encapsulation against the remote PQ pre-key
        var (pqKemCiphertext, pqSharedSecret) = cryptoEngine.PqKemEncapsulate(remoteBundle.PqPreKeyPublic);

        // 6. Derive master shared secret: IKM = F || DH1 || DH2 || DH3 || [DH4] || SS
        SharedSecret masterSecret;
        using (pqSharedSecret)
        {
            masterSecret = cryptoEngine.DerivePqxdhMasterSecret(
                dh1.Span,
                dh2.Span,
                dh3.Span,
                dh4Span,
                pqSharedSecret.Span);
        }

        return DomainResult<X3dhInitiatorResult>.Success(
            new X3dhInitiatorResult(
                masterSecret,
                ephemeralPublicKey,
                initiatorIdentityPublicKey,
                opkIdUsed,
                remoteBundle.PqPreKeyId,
                pqKemCiphertext,
                ephemeralPrivateKey));
    }

    public static DomainResult<SharedSecret> Receive(
        ReadOnlySpan<byte> receiverIdentityPrivateKey,
        ReadOnlySpan<byte> receiverSignedPreKeyPrivateKey,
        ReadOnlySpan<byte> receiverOneTimePreKeyPrivateKeyOrEmpty,
        PqPreKeyPrivateBytes receiverPqPreKeyPrivateKey,
        IdentityKey initiatorIdentityKey,
        DhPublicKey initiatorEphemeralKey,
        PqKemCiphertextBytes pqKemCiphertext,
        ICryptoEngine cryptoEngine)
    {
        if (receiverIdentityPrivateKey.IsEmpty || receiverSignedPreKeyPrivateKey.IsEmpty)
        {
            return DomainResult<SharedSecret>.Failure(
                new DomainError("INVALID_PRIVATE_KEYS", "Receiver identity and signed prekey private keys are required."));
        }

        if (receiverPqPreKeyPrivateKey == null)
        {
            return DomainResult<SharedSecret>.Failure(
                new DomainError("INVALID_PRIVATE_KEYS", "Receiver PQ prekey private key is required."));
        }

        if (initiatorIdentityKey == null || initiatorEphemeralKey == null || pqKemCiphertext == null)
        {
            return DomainResult<SharedSecret>.Failure(
                new DomainError("NULL_KEY_MATERIAL", "Initiator identity key, ephemeral key, and PQ KEM ciphertext cannot be null."));
        }

        // DH1 = DH(SPK_B, IK_A)
        using var dh1 = cryptoEngine.ComputeDiffieHellman(receiverSignedPreKeyPrivateKey, initiatorIdentityKey.Span);

        // DH2 = DH(IK_B, EK_A)
        using var dh2 = cryptoEngine.ComputeDiffieHellman(receiverIdentityPrivateKey, initiatorEphemeralKey.Span);

        // DH3 = DH(SPK_B, EK_A)
        using var dh3 = cryptoEngine.ComputeDiffieHellman(receiverSignedPreKeyPrivateKey, initiatorEphemeralKey.Span);

        // DH4 = DH(OPK_B, EK_A) [optional]
        SharedSecret? dh4 = null;
        if (!receiverOneTimePreKeyPrivateKeyOrEmpty.IsEmpty)
        {
            dh4 = cryptoEngine.ComputeDiffieHellman(receiverOneTimePreKeyPrivateKeyOrEmpty, initiatorEphemeralKey.Span);
        }

        using var dh4Disposable = dh4;
        ReadOnlySpan<byte> dh4Span = dh4 != null ? dh4.Span : default;

        // ML-KEM-1024 decapsulation (implicit rejection: wrong key yields a pseudorandom
        // shared secret that fails downstream AEAD authentication — no separate error path)
        using var pqSharedSecret = cryptoEngine.PqKemDecapsulate(receiverPqPreKeyPrivateKey, pqKemCiphertext);

        var masterSecret = cryptoEngine.DerivePqxdhMasterSecret(
            dh1.Span,
            dh2.Span,
            dh3.Span,
            dh4Span,
            pqSharedSecret.Span);

        return DomainResult<SharedSecret>.Success(masterSecret);
    }
}
