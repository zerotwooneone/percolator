namespace Percolator.Infrastructure.Security;

using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Signal.Interop;

/// <summary>
/// Zero-knowledge group presentation prover (client side) and verifier (relay side).
/// Presentation wire format v2 (137 bytes):
///   [0..4)    magic "ZKP\x02"
///   [4..8)    epoch (big-endian)
///   [8..40)   SHA-256 of the transcript challenge
///   [40]      proof class discriminator (1=Admin, 2=ActiveMember, 3=PendingMember)
///   [41..73)  ephemeral Ed25519 presentation public key
///   [73..137) Ed25519 signature over (epoch || challengeHash || class)
/// The class byte is inside the signed transcript, so it cannot be restated after
/// generation; relay-side verification enforces it against the declared mutation kind
/// (admin mutations require Admin, pending-member self-service requires PendingMember).
/// </summary>
public sealed class ZkgroupCryptographyService : IZkProofEngine, IZkGroupVerifier, IZkGroupCryptoOperations
{
    private static readonly byte[] AuthCredentialMacInfo = "Percolator.GroupV2.AuthCredentialMac"u8.ToArray();
    private const uint PresentationMagic = 0x5A4B5002; // "ZKP\x02"
    private const int PresentationLength = 137;
    private const int ClassOffset = 40;
    private const int PublicKeyOffset = 41;
    private const int SignatureOffset = 73;
    private const int SignedTranscriptLength = 37; // epoch(4) + challengeHash(32) + class(1)

    public ZkPresentationBytes GenerateGroupPresentation(
        uint epoch,
        ReadOnlySpan<byte> transcriptChallenge,
        ReadOnlySpan<byte> groupMasterSecret32,
        ReadOnlySpan<byte> authCredentialMac,
        ZkProofClass proofClass)
    {
        byte[] presentation = new byte[PresentationLength];
        BinaryPrimitives.WriteUInt32BigEndian(presentation.AsSpan(0, 4), PresentationMagic);
        BinaryPrimitives.WriteUInt32BigEndian(presentation.AsSpan(4, 4), epoch);

        Span<byte> challengeHash = stackalloc byte[32];
        SHA256.HashData(transcriptChallenge, challengeHash);
        challengeHash.CopyTo(presentation.AsSpan(8, 32));

        presentation[ClassOffset] = (byte)proofClass;

        Span<byte> privKey = stackalloc byte[32];
        Span<byte> pubKey = stackalloc byte[32];
        SignalCrypto.GenerateEd25519KeyPair(privKey, pubKey);
        pubKey.CopyTo(presentation.AsSpan(PublicKeyOffset, 32));

        Span<byte> proofData = stackalloc byte[SignedTranscriptLength];
        BinaryPrimitives.WriteUInt32BigEndian(proofData[0..4], epoch);
        challengeHash.CopyTo(proofData[4..36]);
        proofData[36] = (byte)proofClass;

        Span<byte> signature = stackalloc byte[64];
        SignalCrypto.Ed25519Sign(privKey, proofData, signature);
        signature.CopyTo(presentation.AsSpan(SignatureOffset, 64));

        // Deterministic zeroization of secret scalar and proof material
        CryptographicOperations.ZeroMemory(privKey);
        CryptographicOperations.ZeroMemory(proofData);
        CryptographicOperations.ZeroMemory(signature);

        return ZkPresentationBytes.FromSpan(presentation);
    }

    public bool VerifyMutationPresentation(
        EpochNumber epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkGroupPublicParams publicParams,
        EncryptedEntriesBlob currentRosterBlob,
        GroupLedgerMutationKind mutationKind)
    {
        var requiredClass = mutationKind.RequiredProofClass();
        return VerifyPresentation(epoch.Value, presentation, transcriptChallenge, requiredClass);
    }

    public bool VerifyMemberPresentation(
        EpochNumber epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkGroupPublicParams publicParams)
    {
        // Any valid membership class may read group state or dispatch messages:
        // active members (incl. admins) for both operations, pending members for reads.
        return VerifyPresentation(epoch.Value, presentation, transcriptChallenge, requiredClass: null);
    }

    public ZkGroupKeyMaterial GenerateGroupMaterial()
    {
        Span<byte> randomness = stackalloc byte[32];
        RandomNumberGenerator.Fill(randomness);

        using var secretParams = SignalCrypto.GenerateGroupSecretParams(randomness);
        using var masterKeyHandle = SignalCrypto.GetGroupMasterKey(secretParams);
        using var publicParamsHandle = SignalCrypto.GetGroupPublicParams(secretParams);

        var masterKey = GroupMasterKey.FromSpan(SignalCrypto.SerializeGroupMasterKey(masterKeyHandle));
        var publicParams = ZkGroupPublicParams.FromSpan(SignalCrypto.SerializeGroupPublicParams(publicParamsHandle));

        Span<byte> blobKeyBytes = stackalloc byte[32];
        SignalCrypto.GetBlobKey(secretParams, blobKeyBytes);
        var blobKey = BlobKey.FromSpan(blobKeyBytes);

        return new ZkGroupKeyMaterial(masterKey, publicParams, blobKey);
    }

    public ZkGroupPublicParams DerivePublicParams(GroupMasterKey masterKey)
    {
        using var masterKeyHandle = SignalCrypto.DeserializeGroupMasterKey(masterKey.Span);
        using var secretParams = SignalCrypto.DeriveGroupSecretParams(masterKeyHandle);
        using var publicParamsHandle = SignalCrypto.GetGroupPublicParams(secretParams);
        return ZkGroupPublicParams.FromSpan(SignalCrypto.SerializeGroupPublicParams(publicParamsHandle));
    }

    public BlobKey DeriveBlobKey(GroupMasterKey masterKey)
    {
        using var masterKeyHandle = SignalCrypto.DeserializeGroupMasterKey(masterKey.Span);
        using var secretParams = SignalCrypto.DeriveGroupSecretParams(masterKeyHandle);
        Span<byte> blobKeyBytes = stackalloc byte[32];
        SignalCrypto.GetBlobKey(secretParams, blobKeyBytes);
        return BlobKey.FromSpan(blobKeyBytes);
    }

    public AuthCredentialMacBytes DeriveAuthCredentialMac(GroupMasterKey masterKey, Percolator.Domain.Identities.PublicIdentityId memberIdentityId)
    {
        Span<byte> mac = stackalloc byte[64];
        HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            masterKey.Span,
            mac,
            salt: memberIdentityId.ToByteArray(),
            info: AuthCredentialMacInfo);
        return AuthCredentialMacBytes.FromSpan(mac);
    }

    private static bool VerifyPresentation(
        uint epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkProofClass? requiredClass)
    {
        if (presentation == null || presentation.Length != PresentationLength)
        {
            return false;
        }

        ReadOnlySpan<byte> span = presentation.Span;
        uint magic = BinaryPrimitives.ReadUInt32BigEndian(span[0..4]);
        if (magic != PresentationMagic)
        {
            return false;
        }

        uint proofEpoch = BinaryPrimitives.ReadUInt32BigEndian(span[4..8]);
        if (proofEpoch != epoch)
        {
            return false;
        }

        var proofClassValue = span[ClassOffset];
        if (proofClassValue is < (byte)ZkProofClass.Admin or > (byte)ZkProofClass.PendingMember)
        {
            return false;
        }

        if (requiredClass.HasValue && proofClassValue != (byte)requiredClass.Value)
        {
            return false;
        }

        ReadOnlySpan<byte> proofChallengeHash = span[8..40];
        Span<byte> actualChallengeHash = stackalloc byte[32];
        SHA256.HashData(transcriptChallenge, actualChallengeHash);

        if (!CryptographicOperations.FixedTimeEquals(proofChallengeHash, actualChallengeHash))
        {
            return false;
        }

        ReadOnlySpan<byte> pubEncoded = span[PublicKeyOffset..(PublicKeyOffset + 32)];
        ReadOnlySpan<byte> signature = span[SignatureOffset..(SignatureOffset + 64)];

        Span<byte> zero32 = stackalloc byte[32];
        if (CryptographicOperations.FixedTimeEquals(pubEncoded, zero32))
        {
            return false;
        }

        Span<byte> proofData = stackalloc byte[SignedTranscriptLength];
        BinaryPrimitives.WriteUInt32BigEndian(proofData[0..4], epoch);
        actualChallengeHash.CopyTo(proofData[4..36]);
        proofData[36] = proofClassValue;

        try
        {
            return SignalCrypto.Ed25519Verify(pubEncoded, proofData, signature);
        }
        catch
        {
            return false;
        }
    }
}
