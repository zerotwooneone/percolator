using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Tests.TestDoubles;

public sealed class FakeZkGroupVerifier : IZkGroupVerifier
{
    public bool AlwaysValid { get; set; } = true;
    public EpochNumber? ExpectedEpoch { get; set; }
    public byte[]? ExpectedTranscriptChallenge { get; set; }
    public GroupLedgerMutationKind? LastMutationKind { get; private set; }
    public EncryptedEntriesBlob? LastRosterBlob { get; private set; }

    public bool VerifyMutationPresentation(
        EpochNumber epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkGroupPublicParams publicParams,
        EncryptedEntriesBlob currentRosterBlob,
        GroupLedgerMutationKind mutationKind)
    {
        LastMutationKind = mutationKind;
        LastRosterBlob = currentRosterBlob;
        return VerifyCore(epoch, presentation, transcriptChallenge, publicParams);
    }

    public bool VerifyMemberPresentation(
        EpochNumber epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkGroupPublicParams publicParams)
    {
        return VerifyCore(epoch, presentation, transcriptChallenge, publicParams);
    }

    private bool VerifyCore(
        EpochNumber epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkGroupPublicParams publicParams)
    {
        if (!AlwaysValid) return false;
        if (ExpectedEpoch.HasValue && ExpectedEpoch.Value != epoch) return false;
        if (ExpectedTranscriptChallenge != null && !transcriptChallenge.SequenceEqual(ExpectedTranscriptChallenge)) return false;
        return presentation.Length > 0 && publicParams.Length > 0;
    }
}
