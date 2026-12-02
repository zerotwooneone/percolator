using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Delivery.Ports;

/// <summary>
/// Relay-side verification port for zero-knowledge group presentations.
/// Implementations authorize roster mutations against the group's public parameters and
/// current encrypted roster blob: <c>Active</c> admin operations for
/// <c>AddPending</c>/<c>DeleteMember</c>/<c>ModifyTitle</c>, and pending-member self-proofs
/// for <c>PromotePending</c>/<c>DeletePending</c>.
/// </summary>
public interface IZkGroupVerifier
{
    bool VerifyMutationPresentation(
        EpochNumber epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkGroupPublicParams publicParams,
        EncryptedEntriesBlob currentRosterBlob,
        GroupLedgerMutationKind mutationKind);

    bool VerifyMemberPresentation(
        EpochNumber epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkGroupPublicParams publicParams);
}
