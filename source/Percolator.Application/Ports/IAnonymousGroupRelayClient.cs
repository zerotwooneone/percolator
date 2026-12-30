using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Application.Ports;

public sealed record CreateGroupRelayRequest(
    ChannelId ChannelId,
    RelayEndpoint RelayEndpoint,
    ZkGroupPublicParams PublicParams,
    ZkPresentationBytes AuthPresentation,
    EncryptedFieldBytes EncryptedTitle,
    EncryptedFieldBytes EncryptedDisappearingTimer,
    EncryptedFieldBytes? CreatorEncryptedProfile,
    IReadOnlyList<(UuidCiphertextBytes InviteeCiphertext, ChannelRole Role)> InitialPendingMembers,
    EncryptedFieldBytes? EncryptedAvatar = null,
    EncryptedFieldBytes? EncryptedDescription = null);

public sealed record ApplyGroupChangeRelayRequest(
    ChannelId ChannelId,
    RelayEndpoint RelayEndpoint,
    EpochNumber ExpectedRevision,
    ZkPresentationBytes AuthPresentation,
    RelayMutationDelta Delta);

public sealed record CreateGroupRelayResult(
    EpochNumber Revision,
    GroupSendEndorsementsResponseBytes? GroupSendEndorsements);

public sealed record GroupChangeRelayResult(
    EpochNumber NewRevision,
    SignedGroupChangeBytes SignedGroupChange,
    GroupSendEndorsementsResponseBytes? GroupSendEndorsements);

public sealed record GroupStateRelaySnapshot(
    EpochNumber Revision,
    ZkGroupPublicParams PublicParams,
    EncryptedFieldBytes EncryptedTitle,
    EncryptedFieldBytes EncryptedDisappearingTimer,
    IReadOnlyList<RelayMemberEntry> ActiveMembers,
    IReadOnlyList<RelayPendingMemberEntry> PendingMembers,
    GroupSendEndorsementsResponseBytes? GroupSendEndorsements,
    EncryptedFieldBytes? EncryptedAvatar = null,
    EncryptedFieldBytes? EncryptedDescription = null);

/// <summary>
/// Driven port for the anonymous group relay operations used by clients.
/// All operations are unauthenticated: authorization is carried exclusively by ZK presentations.
/// </summary>
public interface IAnonymousGroupRelayClient
{
    Task<DomainResult<CreateGroupRelayResult>> CreateGroupAsync(CreateGroupRelayRequest request, CancellationToken ct);

    /// <summary>
    /// Applies a signed group mutation against the relay ledger at the expected revision.
    /// Returns a failure with error code <c>EPOCH_CONFLICT</c> when the relay epoch has moved on.
    /// </summary>
    Task<DomainResult<GroupChangeRelayResult>> ApplyGroupChangeAsync(ApplyGroupChangeRelayRequest request, CancellationToken ct);

    Task<DomainResult<GroupStateRelaySnapshot>> FetchGroupStateAsync(
        ChannelId channelId,
        RelayEndpoint relayEndpoint,
        ZkPresentationBytes authPresentation,
        CancellationToken ct);
}
