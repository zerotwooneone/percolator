using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Security.Ports;

public interface IZkProofEngine
{
    /// <summary>
    /// Generates a zero-knowledge group presentation binding the epoch, transcript challenge,
    /// and asserted <paramref name="proofClass"/> into the signature transcript. The class
    /// cannot be restated after generation; relay-side verification enforces it against the
    /// declared mutation kind.
    /// </summary>
    ZkPresentationBytes GenerateGroupPresentation(
        uint epoch,
        ReadOnlySpan<byte> transcriptChallenge,
        ReadOnlySpan<byte> groupMasterSecret32,
        ReadOnlySpan<byte> authCredentialMac,
        ZkProofClass proofClass);
}
