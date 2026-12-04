using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Groups;

/// <summary>
/// Read model for a single group member, projecting the channel member aggregate
/// state into a flat query shape. Domain types only — no persistence concerns.
/// </summary>
public sealed record GroupMemberReadModel(
    PublicIdentityId MemberId,
    ChannelRole Role,
    MembershipState State);

/// <summary>
/// Dedicated CQRS read query for group membership. Per-member
/// <see cref="MembershipState"/> is surfaced through this service only — never
/// bloated into conversation-list summaries.
/// </summary>
public interface IGroupMemberQueryService
{
    /// <summary>
    /// Returns all members of the given group channel with their roles and
    /// membership states, or an empty list when the channel is unknown.
    /// </summary>
    Task<IReadOnlyList<GroupMemberReadModel>> GetGroupMembersAsync(
        ChannelId channelId,
        CancellationToken ct = default);
}
