using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.GroupInvitations;

/// <summary>
/// Handles pairwise transport of group invitation messages and inbound invitation persistence.
/// Accept/decline orchestration lives in <c>IGroupLifecycleService</c> — invitations are
/// self-promoted or self-declined through the anonymous group relay, never through this service.
/// </summary>
public sealed class GroupInvitationService
{
    private static readonly DomainError DuplicateInvitationError = new("DUPLICATE_INVITATION", "Group invitation already exists.");

    private readonly IGroupInvitationRepository _invitationRepo;
    private readonly IPayloadSender _payloadSender;
    private readonly IPayloadSerializer _serializer;

    public GroupInvitationService(
        IGroupInvitationRepository invitationRepo,
        IPayloadSender payloadSender,
        IPayloadSerializer serializer)
    {
        _invitationRepo = invitationRepo ?? throw new ArgumentNullException(nameof(invitationRepo));
        _payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
        _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
    }

    public async ValueTask<DomainResult> SendInvitationAsync(
        GroupInvitationDto dto,
        ChannelId directChannelId,
        PublicIdentityId inviteeId,
        DeviceId inviteeDeviceId,
        DeliveryRoute route,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dto);

        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.GroupInvitation, dto);
        var outboundContext = new OutboundPayloadContext(
            directChannelId,
            dto.InviterId,
            inviteeId,
            inviteeDeviceId,
            AppId.Chat,
            envelopeBytes,
            route);

        return await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
    }

    public async ValueTask<DomainResult> ReceiveInvitationAsync(GroupInvitationDto dto, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dto);

        var existing = await _invitationRepo.GetByIdAsync(dto.InvitationId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return DomainResult.Failure(DuplicateInvitationError);
        }

        var invitation = new PendingGroupInvitation(
            dto.InvitationId,
            dto.TargetGroupChannelId,
            dto.GroupName,
            dto.InviterId,
            dto.RelayEndpoint,
            dto.ExpiresAtUnixMs,
            initialMembers: dto.Members,
            groupMasterKey: dto.GroupMasterKey,
            zkGroupPublicParams: dto.ZkGroupPublicParams,
            revision: dto.Revision);

        await _invitationRepo.AddAsync(invitation, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }
}