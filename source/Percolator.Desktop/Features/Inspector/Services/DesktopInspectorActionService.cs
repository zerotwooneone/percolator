namespace Percolator.Desktop.Features.Inspector.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Application.Connections;
using Percolator.Application.Delivery;
using Percolator.Application.Ports;
using Percolator.Application.Profiles;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Threading;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

public sealed class DesktopInspectorActionService : IInspectorActionService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IPeerVerificationWorkflow _peerVerificationWorkflow;
    private readonly IPeerDeletionWorkflow _peerDeletionWorkflow;
    private readonly IRelayDeletionWorkflow _relayDeletionWorkflow;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IGroupAvatarCache _groupAvatarCache;

    public DesktopInspectorActionService(
        IServiceScopeFactory scopeFactory,
        IPeerVerificationWorkflow peerVerificationWorkflow,
        IPeerDeletionWorkflow peerDeletionWorkflow,
        IRelayDeletionWorkflow relayDeletionWorkflow,
        IRelayDirectory relayDirectory,
        IGroupAvatarCache groupAvatarCache)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _peerVerificationWorkflow = peerVerificationWorkflow ?? throw new ArgumentNullException(nameof(peerVerificationWorkflow));
        _peerDeletionWorkflow = peerDeletionWorkflow ?? throw new ArgumentNullException(nameof(peerDeletionWorkflow));
        _relayDeletionWorkflow = relayDeletionWorkflow ?? throw new ArgumentNullException(nameof(relayDeletionWorkflow));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _groupAvatarCache = groupAvatarCache ?? throw new ArgumentNullException(nameof(groupAvatarCache));
    }

    public async Task<DomainResult> SetDisappearingTimerAsync(ChannelId channelId, uint? seconds, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IChatService>()
                .SetDisappearingTimerAsync(channelId, seconds, t).AsTask(), ct)
            .ConfigureAwait(false);
    }

    public async Task<DomainResult> SetGroupDisappearingTimerAsync(
        ChannelId channelId, PublicIdentityId actorId, uint? seconds, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>()
                .SetGroupDisappearingTimerAsync(channelId, actorId, seconds, t).AsTask(), ct)
            .ConfigureAwait(false);
    }

    public async Task<DomainResult> ChangeGroupMemberRoleAsync(
        ChannelId channelId, PublicIdentityId actorId, PublicIdentityId targetId, ChannelRole newRole, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>()
                .ChangeMemberRoleAsync(new ChangeGroupMemberRoleCommand(channelId, actorId, targetId, newRole), t).AsTask(), ct)
            .ConfigureAwait(false);
    }

    public async Task<DomainResult> SetGroupAvatarAsync(
        ChannelId channelId, PublicIdentityId actorId, GroupAvatarUpload? avatar, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>()
                .SetGroupAvatarAsync(new SetGroupAvatarCommand(channelId, actorId, avatar), t).AsTask(), ct)
            .ConfigureAwait(false);
    }

    public async Task<DomainResult> SetGroupDescriptionAsync(
        ChannelId channelId, PublicIdentityId actorId, string? description, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>()
                .SetGroupDescriptionAsync(new SetGroupDescriptionCommand(channelId, actorId, description), t).AsTask(), ct)
            .ConfigureAwait(false);
    }

    public async Task<uint?> GetDirectChannelTimerAsync(ChannelId channelId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(async t =>
            (await scope.ServiceProvider.GetRequiredService<IChannelRepository>()
                .GetDirectByIdAsync(channelId, t).ConfigureAwait(false))?.DisappearingMessageTimerSeconds, ct)
            .ConfigureAwait(false);
    }

    public async Task<byte[]?> GetGroupAvatarBytesAsync(ChannelId channelId, CancellationToken ct = default) =>
        // The canonical fetch pipeline lives in the session-singleton GroupAvatarCache
        // ([UISS-011]); no hint — callers here never carry the read model's hash.
        await _groupAvatarCache.GetAvatarAsync(channelId, avatarHashHint: null, ct).ConfigureAwait(false);

    public async Task<DomainResult> RenameGroupAsync(
        ChannelId channelId, PublicIdentityId actorId, string newTitle, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>()
                .RenameGroupAsync(new RenameGroupCommand(channelId, actorId, newTitle), t).AsTask(), ct)
            .ConfigureAwait(false);
    }

    public async Task<DomainResult> EvictGroupMemberAsync(
        ChannelId channelId, PublicIdentityId actorId, PublicIdentityId targetId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>()
                .EvictGroupMemberAsync(new EvictGroupMemberCommand(channelId, actorId, targetId), t).AsTask(), ct)
            .ConfigureAwait(false);
    }

    public async Task<DomainResult<InvitationId>> InviteGroupMemberAsync(
        ChannelId channelId, PublicIdentityId actorId, PublicIdentityId inviteeId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>()
                .InviteGroupMemberAsync(new InviteGroupMemberCommand(channelId, actorId, inviteeId), t).AsTask(), ct)
            .ConfigureAwait(false);
    }

    public async Task<PeerProfileReadModel?> GetPeerProfileAsync(
        PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IPeerProfileQueryService>()
                .GetProfileAsync(ownerId, peerId, t), ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>> GetPeerProfilesAsync(
        PublicIdentityId ownerId, IEnumerable<PublicIdentityId> peerIds, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        return await OffUiThread.RunAsync(
            t => scope.ServiceProvider.GetRequiredService<IPeerProfileQueryService>()
                .GetProfilesAsync(ownerId, peerIds, t), ct)
            .ConfigureAwait(false);
    }

    public Task<DomainResult> AcknowledgeKeyChangeAsync(
        PublicIdentityId ownerId, PublicIdentityId peerId, IdentityKey expectedKey, CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => _peerVerificationWorkflow.AcknowledgeKeyChangeAsync(ownerId, peerId, expectedKey, t), ct);

    public Task<DomainResult> SetVerificationStatusAsync(
        PublicIdentityId ownerId, PublicIdentityId peerId, IdentityKey expectedKey, IdentityVerificationStatus status, CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => _peerVerificationWorkflow.SetVerificationStatusAsync(ownerId, peerId, expectedKey, status, t), ct);

    public Task<DomainResult> ClearChannelHistoryAsync(
        PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => _peerDeletionWorkflow.ClearChannelHistoryAsync(ownerId, channelId, t), ct);

    public Task<DomainResult> BlockContactAsync(
        PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => _peerDeletionWorkflow.BlockPeerAsync(ownerId, peerId, t), ct);

    public Task<DomainResult> DeleteContactAsync(
        PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => _peerDeletionWorkflow.DeletePeerAsync(ownerId, peerId, t), ct);

    public Task<DomainResult> UnlinkRelayAsync(
        PublicIdentityId ownerId, PublicIdentityId relayId, bool purgeOrDeleteMailbox, CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => _relayDeletionWorkflow.UnlinkPersonaFromRelayAsync(ownerId, relayId, purgeOrDeleteMailbox, t), ct);

    public async Task<RelayDirectoryEntry?> GetRelayEntryAsync(PublicIdentityId relayId, CancellationToken ct = default) =>
        (await OffUiThread.RunAsync(t => _relayDirectory.ListAsync(t), ct).ConfigureAwait(false))
            .FirstOrDefault(e => e.RelayIdentityId == relayId);
}
