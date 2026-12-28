using Percolator.Domain.Identities;

namespace Percolator.Application.Delivery.Ports;

public interface IOutboxRepository
{
    Task<OutboxJob?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<OutboxJob>> GetPendingJobsForOwnerAsync(PublicIdentityId ownerId, CancellationToken ct = default);
    Task<IReadOnlyList<OutboxJob>> GetDuePendingJobsAsync(DateTimeOffset asOfUtc, int limit = 50, CancellationToken ct = default);
    Task<IReadOnlyList<OutboxJob>> ClaimDuePendingJobsAsync(int batchSize, string workerInstanceId, TimeSpan leaseDuration, CancellationToken ct = default);
    Task<bool> HasPendingPairwiseJobsForChannelAsync(PublicIdentityId ownerId, Domain.Channels.ValueObjects.ChannelId channelId, CancellationToken ct = default);
    Task SaveAsync(OutboxJob job, CancellationToken ct = default);
}
