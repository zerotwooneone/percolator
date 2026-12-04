using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Tests.TestDoubles;

public sealed class FakeZkProofEngine : IZkProofEngine
{
    public bool AlwaysValid { get; set; } = true;
    public uint? ExpectedEpoch { get; set; }
    public byte[]? ExpectedTranscriptChallenge { get; set; }

    public ZkPresentationBytes GenerateGroupPresentation(
        uint epoch,
        ReadOnlySpan<byte> transcriptChallenge,
        ReadOnlySpan<byte> groupMasterSecret32,
        ReadOnlySpan<byte> authCredentialMac,
        ZkProofClass proofClass)
    {
        var dummy = new byte[64];
        dummy[0] = (byte)(epoch & 0xFF);
        dummy[63] = (byte)proofClass;
        return ZkPresentationBytes.FromBytesOwned(dummy);
    }
}
