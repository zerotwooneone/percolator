using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;

namespace Percolator.Apps.Chat.Features.Groups;

/// <summary>
/// Dedicated CQRS read query for a group's current epoch. Exposes the epoch number
/// only — group credential key material never leaves the vault store through this port.
/// </summary>
public interface IGroupEpochQueryService
{
    /// <summary>
    /// Returns the group's current epoch, or null when no credentials exist for the channel.
    /// </summary>
    Task<uint?> GetCurrentEpochAsync(ChannelId channelId, CancellationToken ct = default);
}
