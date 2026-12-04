using System.Security.Cryptography;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.IntegrationTests.TestDoubles;

/// <summary>
/// Scenario test double backing both the prover and verifier ports. Test wire format
/// (69 bytes): epoch(4) || masterKey(32) || challengeHash(32) || proofClass(1).
/// Verification enforces the proof class against the mutation kind exactly like the
/// production verifier so scenario tests exercise the same authorization matrix.
/// </summary>
public sealed class ScenarioZkProofEngine : IZkProofEngine, IZkGroupVerifier
{
    private const int PresentationLength = 69;

    public bool ShouldFailValidation { get; set; } = false;

    public ZkPresentationBytes GenerateGroupPresentation(
        uint epoch,
        ReadOnlySpan<byte> transcriptChallenge,
        ReadOnlySpan<byte> groupMasterSecret32,
        ReadOnlySpan<byte> authCredentialMac,
        ZkProofClass proofClass)
    {
        var proof = new byte[PresentationLength];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(proof.AsSpan(0, 4), epoch);
        groupMasterSecret32[..Math.Min(32, groupMasterSecret32.Length)].CopyTo(proof.AsSpan(4, 32));
        SHA256.HashData(transcriptChallenge, proof.AsSpan(36, 32));
        proof[68] = (byte)proofClass;

        return ZkPresentationBytes.FromBytesOwned(proof);
    }

    public bool VerifyMutationPresentation(
        EpochNumber epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkGroupPublicParams publicParams,
        EncryptedEntriesBlob currentRosterBlob,
        GroupLedgerMutationKind mutationKind)
    {
        return VerifyCore(epoch.Value, presentation, transcriptChallenge, mutationKind.RequiredProofClass());
    }

    public bool VerifyMemberPresentation(
        EpochNumber epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkGroupPublicParams publicParams)
    {
        return VerifyCore(epoch.Value, presentation, transcriptChallenge, requiredClass: null);
    }

    private bool VerifyCore(
        uint epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkProofClass? requiredClass)
    {
        if (ShouldFailValidation) return false;
        if (presentation.Span.Length < PresentationLength) return false;

        uint presentedEpoch = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(presentation.Span[..4]);
        if (presentedEpoch != epoch) return false;

        var proofClass = presentation.Span[68];
        if (proofClass is < (byte)ZkProofClass.Admin or > (byte)ZkProofClass.PendingMember) return false;
        if (requiredClass.HasValue && proofClass != (byte)requiredClass.Value) return false;

        // Verify challenge commitment
        Span<byte> expectedChallengeHash = stackalloc byte[32];
        SHA256.HashData(transcriptChallenge, expectedChallengeHash);

        if (!CryptographicOperations.FixedTimeEquals(presentation.Span.Slice(36, 32), expectedChallengeHash))
        {
            return false;
        }

        // Verify non-zero master key material was presented
        Span<byte> zero32 = stackalloc byte[32];
        if (CryptographicOperations.FixedTimeEquals(presentation.Span.Slice(4, 32), zero32))
        {
            return false;
        }

        return true;
    }
}
