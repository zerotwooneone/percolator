using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Apps.Chat.Features.Groups;

/// <summary>
/// Read model for a group's GV2 profile surface — title, timer, avatar state,
/// description, the member roster, and the channel's relay dial hint. Domain
/// types only; callers that need the raw avatar bytes deserialize
/// <see cref="EncryptedGroupAvatar.SerializedReference"/> via
/// <c>IGroupAvatarReferenceSerializer</c> and download through
/// <c>IBlobStorageService</c>.
/// </summary>
public sealed record GroupProfileReadModel(
    ChannelId ChannelId,
    string Title,
    uint? DisappearingMessageTimerSeconds,
    GroupAvatarState Avatar,
    GroupDescription? Description,
    IReadOnlyList<GroupMemberReadModel> Members,
    RelayEndpoint? RelayEndpoint);

/// <summary>
/// Dedicated CQRS read query for the group's GV2 profile (avatar + description +
/// roster). Per strict CQRS, writes go through <see cref="IGroupLifecycleService"/>.
/// </summary>
public interface IGroupProfileQueryService
{
    /// <summary>
    /// Returns the group's profile read model, or <c>null</c> when the channel is
    /// unknown or not a group.
    /// </summary>
    Task<GroupProfileReadModel?> GetGroupProfileAsync(
        ChannelId channelId,
        CancellationToken ct = default);
}
