namespace Percolator.Apps.Chat.Features.GroupInvitations;

using System;
using System.Collections.Generic;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;

public sealed record GroupInvitationReceivedApplicationEvent(
    PublicIdentityId RecipientIdentityId,
    InvitationId InvitationId,
    ChannelId TargetGroupChannelId,
    string GroupName,
    PublicIdentityId InviterId,
    string? RelayEndpoint,
    IReadOnlyList<PublicIdentityId>? InitialMembers,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}

public sealed record GroupInvitationResponseReceivedApplicationEvent(
    InvitationId InvitationId,
    ChannelId TargetGroupChannelId,
    PublicIdentityId ResponderId,
    bool Accepted,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
