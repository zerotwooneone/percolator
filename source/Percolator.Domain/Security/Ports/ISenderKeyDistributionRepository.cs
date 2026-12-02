using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Security.Ports;

/// <summary>
/// Port for tracking which recipient devices have received a group sender-key chain,
/// supporting lazy distribution and lazy rotation on member removal.
/// </summary>
public interface ISenderKeyDistributionRepository
{
    Task<IReadOnlyCollection<SenderKeyDistributionRecord>> GetDistributedRecipientsAsync(
        ChannelId channelId,
        SenderKeyChainId chainId,
        CancellationToken cancellationToken = default);

    Task MarkDistributedAsync(SenderKeyDistributionRecord record, CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears all distribution records for a channel. Called on member removal to trigger lazy rotation.
    /// </summary>
    Task ClearForChannelAsync(ChannelId channelId, CancellationToken cancellationToken = default);
}
