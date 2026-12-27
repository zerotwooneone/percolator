namespace Percolator.Desktop.Features.Inspector.Services;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// Inspector command facade. Singleton; executes scoped Application/Apps.Chat services
/// inside an inner scope so the inspector ViewModel stays free of scoped dependencies
/// ([VM-019]: root-resolved VMs may not inject Scoped services or IServiceScopeFactory).
/// </summary>
public interface IInspectorActionService
{
    Task<DomainResult> SetDisappearingTimerAsync(ChannelId channelId, uint seconds, CancellationToken ct = default);
    Task<DomainResult> SetGroupDisappearingTimerAsync(ChannelId channelId, PublicIdentityId actorId, uint seconds, CancellationToken ct = default);
    Task<DomainResult> RenameGroupAsync(ChannelId channelId, PublicIdentityId actorId, string newTitle, CancellationToken ct = default);
    Task<DomainResult> EvictGroupMemberAsync(ChannelId channelId, PublicIdentityId actorId, PublicIdentityId targetId, CancellationToken ct = default);
    Task<DomainResult<InvitationId>> InviteGroupMemberAsync(ChannelId channelId, PublicIdentityId actorId, PublicIdentityId inviteeId, CancellationToken ct = default);

    Task<PeerProfileReadModel?> GetPeerProfileAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>> GetPeerProfilesAsync(
        PublicIdentityId ownerId, IEnumerable<PublicIdentityId> peerIds, CancellationToken ct = default);

    Task<DomainResult> AcknowledgeKeyChangeAsync(PublicIdentityId ownerId, PublicIdentityId peerId, IdentityKey expectedKey, CancellationToken ct = default);
    Task<DomainResult> SetVerificationStatusAsync(
        PublicIdentityId ownerId, PublicIdentityId peerId, IdentityKey expectedKey, IdentityVerificationStatus status, CancellationToken ct = default);

    Task<DomainResult> ClearChannelHistoryAsync(PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default);
    Task<DomainResult> BlockContactAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default);
    Task<DomainResult> DeleteContactAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default);
    Task<DomainResult> UnlinkRelayAsync(PublicIdentityId ownerId, PublicIdentityId relayId, bool purgeOrDeleteMailbox, CancellationToken ct = default);

    Task<RelayDirectoryEntry?> GetRelayEntryAsync(PublicIdentityId relayId, CancellationToken ct = default);
}
