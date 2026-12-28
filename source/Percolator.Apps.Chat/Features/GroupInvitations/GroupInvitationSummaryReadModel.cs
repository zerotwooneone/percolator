using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.GroupInvitations;

public sealed record GroupInvitationSummaryReadModel(
    PublicIdentityId RecipientIdentityId,
    InvitationId InvitationId,
    ChannelId TargetGroupChannelId,
    string GroupName,
    PublicIdentityId InviterId,
    ulong ExpiresAtUnixMs,
    GroupInvitationStatus Status,
    string? RelayEndpoint = null);
