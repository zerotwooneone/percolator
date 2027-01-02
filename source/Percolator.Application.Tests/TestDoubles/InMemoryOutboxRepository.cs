using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryOutboxRepository : IOutboxRepository
{
    private readonly Dictionary<Guid, OutboxJob> _jobs = [];
    private readonly IDateTimeProvider? _timeProvider;

    public InMemoryOutboxRepository(IDateTimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider;
    }

    private DateTimeOffset Now => _timeProvider?.UtcNow ?? DateTimeOffset.UtcNow;

    public IReadOnlyCollection<OutboxJob> AllJobs => _jobs.Values;

    public Task<OutboxJob?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        _jobs.TryGetValue(id, out var job);
        return Task.FromResult(job);
    }

    public Task<IReadOnlyList<OutboxJob>> GetPendingJobsForOwnerAsync(PublicIdentityId ownerId, CancellationToken ct = default)
    {
        IReadOnlyList<OutboxJob> result = _jobs.Values
            .Where(j => j.OwnerIdentityId == ownerId && j.Status == OutboxStatus.Pending)
            .ToList();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<OutboxJob>> GetDuePendingJobsAsync(DateTimeOffset asOfUtc, int limit = 50, CancellationToken ct = default)
    {
        IReadOnlyList<OutboxJob> result = _jobs.Values
            .Where(j => j.Status == OutboxStatus.Pending && j.NextAttemptAtUtc <= asOfUtc)
            .Take(limit)
            .ToList();
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<OutboxJob>> ClaimDuePendingJobsAsync(int batchSize, string workerInstanceId, TimeSpan leaseDuration, CancellationToken ct = default)
    {
        var now = Now;
        var due = _jobs.Values
            .Where(j => j.Status == OutboxStatus.Pending && j.NextAttemptAtUtc <= now)
            .Take(batchSize)
            .ToList();

        foreach (var job in due)
        {
            job.MarkInFlight();
        }

        return Task.FromResult<IReadOnlyList<OutboxJob>>(due);
    }

    public Task<bool> HasPendingPairwiseJobsForChannelAsync(PublicIdentityId ownerId, Percolator.Domain.Channels.ValueObjects.ChannelId channelId, CancellationToken ct = default)
    {
        var now = Now;
        var pending = _jobs.Values.Any(j =>
            j.OwnerIdentityId == ownerId &&
            j.ChannelId == channelId &&
            j.Route.Type == DeliveryRouteType.RelayedOneToOne &&
            ((j.Status == OutboxStatus.InFlight && j.NextAttemptAtUtc > now)
             || (j.RetryCount == 0 && (j.Status == OutboxStatus.Pending || j.Status == OutboxStatus.InFlight))));
        return Task.FromResult(pending);
    }

    public Task SaveAsync(OutboxJob job, CancellationToken ct = default)
    {
        _jobs[job.Id] = job;
        return Task.CompletedTask;
    }

    public void Remove(Guid id) => _jobs.Remove(id);
}
