using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Simulator.Features.Topology;
using R3;

namespace Percolator.Simulator.Features.Nodes;

public interface IPersonaNodeFacade
{
    SimulatedNodeId NodeId { get; }
    PublicIdentityId PublicIdentityId { get; }
    string DisplayName { get; }
    byte[] IdenticonPng { get; }
    ReadOnlyReactiveProperty<bool> IsDrainActive { get; }
    Observable<PersonaDomainEvent> Events { get; }

    Task SetDrainActiveAsync(bool active);
    Task<IReadOnlyList<LinkedExchangeReadModel>> GetLinkedExchangesAsync(CancellationToken ct = default);
    Task<DomainResult> LinkExchangeAsync(RelayEndpoint endpoint, CancellationToken ct = default);
    Task<DomainResult> UnlinkExchangeAsync(RelayEndpoint endpoint, CancellationToken ct = default);
    Task<DomainResult> ForceReDrainAsync(RelayEndpoint endpoint, CancellationToken ct = default);

    Task<DomainResult<string>> CreateInvitationAsync(RelayEndpoint endpoint, CancellationToken ct = default);
    Task<DomainResult> ConnectWithInvitationAsync(string inviteUri, CancellationToken ct = default);
    Task<IReadOnlyList<PendingInboundRequestReadModel>> GetPendingInboundRequestsAsync(CancellationToken ct = default);
    Task<DomainResult> ApproveInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default);
    Task<DomainResult> RejectInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default);
    Task<DomainResult> BlockInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default);

    Task<IReadOnlyList<ConversationSummaryReadModel>> GetConversationsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ChatMessageReadModel>> GetTranscriptAsync(ChannelId channelId, CancellationToken ct = default);
    Task<DomainResult> SendDirectMessageAsync(ChannelId channelId, string text, TimeSpan? expireAfter = null, CancellationToken ct = default);
    Task<DomainResult> EditMessageAsync(ChannelId channelId, Guid messageId, string newText, CancellationToken ct = default);
    Task<DomainResult> MarkConversationReadAsync(ChannelId channelId, CancellationToken ct = default);
    Task<DomainResult> AddReactionAsync(ChannelId channelId, Guid messageId, string emoji, CancellationToken ct = default);
    Task<DomainResult> DeleteMessageAsync(ChannelId channelId, Guid messageId, CancellationToken ct = default);
    Task<DomainResult> SetDisappearingTimerAsync(ChannelId channelId, uint? timerSeconds, CancellationToken ct = default);
    Task<DomainResult> SendAttachmentAsync(ChannelId channelId, string filePath, CancellationToken ct = default);

    Task SetFileTransferIngressEnabledAsync(bool enabled, CancellationToken ct = default);
    Task SetDownloadRateLimitAsync(long? maxBytesPerSecond, CancellationToken ct = default);
    Task<DomainResult<TransferSessionId>> InitiateFileTransferAsync(
        ChannelId channelId,
        RootDirectoryPath sourceRoot,
        IReadOnlyList<SanitizedRelativePath> relativePaths,
        RootBundleName? customBundleName = null,
        CancellationToken ct = default);
    Task<DomainResult> AcceptFileTransferAsync(TransferSessionId sessionId, RootDirectoryPath destinationFolder, CancellationToken ct = default);
    Task<DomainResult> PauseFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default);
    Task<DomainResult> ResumeFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default);
    Task<DomainResult> CancelFileTransferAsync(TransferSessionId sessionId, TransferTerminationReason reason, CancellationToken ct = default);
    Task<DomainResult> StopSeedingFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default);
    Task<IReadOnlyList<TransferSessionReadModel>> GetFileTransfersAsync(CancellationToken ct = default);

    Task<DomainResult<ChannelId>> CreateGroupAsync(string title, RelayEndpoint relay, IReadOnlyList<PublicIdentityId> members, string? description = null, byte[]? avatarImageBytes = null, string? avatarMimeType = null, CancellationToken ct = default);
    Task<IReadOnlyList<PendingGroupInviteReadModel>> GetPendingGroupInvitesAsync(CancellationToken ct = default);
    Task<DomainResult> AcceptGroupInviteAsync(string invitationId, CancellationToken ct = default);
    Task<DomainResult> DeclineGroupInviteAsync(string invitationId, CancellationToken ct = default);
    Task<DomainResult> AcceptGroupInviteAsync(ChannelId channelId, string groupName, CancellationToken ct = default);
    Task<DomainResult> SendGroupMessageAsync(ChannelId channelId, string text, CancellationToken ct = default);
    Task<DomainResult> EvictGroupMemberAsync(ChannelId channelId, PublicIdentityId memberToEvict, CancellationToken ct = default);
    Task<DomainResult> RenameGroupAsync(ChannelId channelId, string newTitle, CancellationToken ct = default);

    /// <summary>
    /// Returns the persona's own local group ledger epoch when the persona is an ACTIVE
    /// member of the group, or null when the persona is not an active member (declined,
    /// evicted, expired, or never joined). Read-only CQRS query against the persona's
    /// own scoped services — zero cross-persona access.
    /// </summary>
    Task<ulong?> GetGroupEpochAsync(ChannelId channelId, CancellationToken ct = default);

    /// <summary>
    /// Per-member membership state for a group channel via the persona's own scoped
    /// CQRS read query — never cross-persona, never part of conversation summaries.
    /// </summary>
    Task<IReadOnlyList<Percolator.Apps.Chat.Features.Groups.GroupMemberReadModel>> GetGroupMembersAsync(ChannelId channelId, CancellationToken ct = default);

    Task<DomainResult> IntroducePeerAsync(ChannelId channelId, PublicIdentityId candidatePeerId, string? note = null, CancellationToken ct = default);
    Task<IReadOnlyList<IntroductionConsentReadModel>> GetPendingIntroductionConsentsAsync(CancellationToken ct = default);
    Task<DomainResult> RespondToIntroductionConsentAsync(Percolator.Domain.Identities.ValueObjects.IntroductionConsentId consentId, IntroductionConsentDecision decision, CancellationToken ct = default);

    Task<DomainResult> RerollProfileAsync(string? newDisplayName = null, CancellationToken ct = default);
    Task<string?> GetPeerProfileDisplayNameAsync(PublicIdentityId peerId, CancellationToken ct = default);
    Task<PersonaCryptoStateReadModel> GetCryptoStateAsync(CancellationToken ct = default);
    Task<DomainResult> RotateSignedPreKeyAsync(CancellationToken ct = default);
    Task<DomainResult> ReplenishOneTimePreKeysAsync(CancellationToken ct = default);
    Task<DomainResult> ChangeGroupMemberRoleAsync(ChannelId channelId, PublicIdentityId targetMemberId, Percolator.Domain.Channels.ValueObjects.ChannelRole newRole, CancellationToken ct = default);
    Task<DomainResult<Percolator.Apps.Chat.Features.GroupInvitations.InvitationId>> InviteGroupMemberAsync(ChannelId channelId, PublicIdentityId inviteeId, Percolator.Domain.Channels.ValueObjects.ChannelRole role = Percolator.Domain.Channels.ValueObjects.ChannelRole.Member, CancellationToken ct = default);
    Task<DomainResult> UpdateOwnGroupProfileAsync(ChannelId channelId, CancellationToken ct = default);

    /// <summary>
    /// Admin-only GV2 group-profile avatar mutation. Passing null <paramref name="imageBytes"/>
    /// clears the custom avatar back to the identicon fallback.
    /// </summary>
    Task<DomainResult> SetGroupAvatarAsync(ChannelId channelId, byte[]? imageBytes, string? mimeType = null, CancellationToken ct = default);

    /// <summary>
    /// Admin-only GV2 group-profile description mutation; null/whitespace clears it.
    /// </summary>
    Task<DomainResult> SetGroupDescriptionAsync(ChannelId channelId, string? description, CancellationToken ct = default);

    /// <summary>
    /// Group profile read model (title, timer, avatar state, description, roster) via
    /// the persona's own scoped CQRS read query.
    /// </summary>
    Task<Percolator.Apps.Chat.Features.Groups.GroupProfileReadModel?> GetGroupProfileAsync(ChannelId channelId, CancellationToken ct = default);
}
