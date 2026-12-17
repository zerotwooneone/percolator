using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;

namespace Percolator.Application.Delivery;

/// <summary>
/// Drains due outbox jobs onto the transport. 1:1 relayed jobs are batched per
/// (owner, recipient, relay) and dispatched atomically across the recipient's devices;
/// a relay <c>MismatchedDeviceSet</c> triggers device-set healing and exactly one retry
/// before the batch is failed. Group broadcasts and non-fan-out jobs dispatch individually.
/// </summary>
public sealed class OutboxWorker
{
    private readonly IOutboxRepository _repository;
    private readonly ITransportDispatcher _dispatcher;
    private readonly IDateTimeProvider _timeProvider;
    private readonly MismatchedDeviceHealer _healer;

    public OutboxWorker(
        IOutboxRepository repository,
        ITransportDispatcher dispatcher,
        IDateTimeProvider timeProvider,
        MismatchedDeviceHealer healer)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _healer = healer ?? throw new ArgumentNullException(nameof(healer));
    }

    public async Task<int> ProcessBatchAsync(int batchSize = 50, CancellationToken ct = default)
    {
        var dueJobs = await _repository.ClaimDuePendingJobsAsync(batchSize, Guid.NewGuid().ToString("N"), TimeSpan.FromMinutes(1), ct);
        int processedCount = 0;

        var oneToOneGroups = new Dictionary<(Domain.Identities.PublicIdentityId Owner, Domain.Identities.PublicIdentityId Recipient, string Relay), List<OutboxJob>>();
        var individualJobs = new List<OutboxJob>();

        foreach (var job in dueJobs)
        {
            if (job.Route.Type == DeliveryRouteType.RelayedOneToOne &&
                job.RecipientIdentityId.HasValue &&
                job.RecipientDeviceId.HasValue)
            {
                var key = (job.OwnerIdentityId, job.RecipientIdentityId.Value, job.Route.RelayEndpoint.Value);
                if (!oneToOneGroups.TryGetValue(key, out var list))
                {
                    list = [];
                    oneToOneGroups[key] = list;
                }
                list.Add(job);
            }
            else
            {
                individualJobs.Add(job);
            }
        }

        foreach (var job in individualJobs)
        {
            if (ct.IsCancellationRequested) break;

            var sendResult = await _dispatcher.SendAsync(job, ct);
            if (sendResult.IsSuccess)
            {
                job.MarkDelivered(_timeProvider);
            }
            else
            {
                var nextAttempt = OutboxRetryPolicy.CalculateNextAttempt(job.RetryCount, _timeProvider.UtcNow);
                job.RecordFailure(nextAttempt);
            }

            await _repository.SaveAsync(job, ct);
            processedCount++;
        }

        foreach (var group in oneToOneGroups.Values)
        {
            if (ct.IsCancellationRequested) break;
            processedCount += await ProcessMultiDeviceGroupAsync(group, ct).ConfigureAwait(false);
        }

        return processedCount;
    }

    /// <summary>
    /// Dispatches one atomic round per device subset: when several jobs target the same device
    /// only the first joins each round (the enqueue map is keyed by device), remainder jobs
    /// dispatch in subsequent rounds after earlier ones settle.
    /// </summary>
    private async Task<int> ProcessMultiDeviceGroupAsync(List<OutboxJob> jobs, CancellationToken ct)
    {
        var processed = 0;
        var remaining = new List<OutboxJob>(jobs);

        while (remaining.Count > 0)
        {
            if (ct.IsCancellationRequested) break;

            var round = new List<OutboxJob>();
            var seenDevices = new HashSet<Domain.Identities.ValueObjects.DeviceId>();
            var deferred = new List<OutboxJob>();
            foreach (var job in remaining)
            {
                if (seenDevices.Add(job.RecipientDeviceId!.Value))
                {
                    round.Add(job);
                }
                else
                {
                    deferred.Add(job);
                }
            }

            var sendResult = await _dispatcher.SendMultiDeviceAsync(round, ct).ConfigureAwait(false);
            var mismatch = sendResult.IsSuccess ? sendResult.Value : null;

            var retiredExtraJobs = new List<OutboxJob>();
            if (sendResult.IsSuccess && mismatch != null)
            {
                // Atomic rejection, zero partial writes: heal the device set and retry once.
                var sample = round[0];
                await _healer.HealAsync(sample.OwnerIdentityId, mismatch, sample.Route.RelayEndpoint, ct: ct).ConfigureAwait(false);

                // Drop jobs targeting devices the relay reported as Extra (unlinked/removed)
                // so the immediate retry does not fail again on the same removed device.
                if (mismatch.ExtraDevices.Count > 0)
                {
                    var extraSet = new HashSet<Domain.Identities.ValueObjects.DeviceId>(mismatch.ExtraDevices);
                    var filtered = new List<OutboxJob>(round.Count);
                    foreach (var job in round)
                    {
                        if (extraSet.Contains(job.RecipientDeviceId!.Value))
                        {
                            retiredExtraJobs.Add(job);
                        }
                        else
                        {
                            filtered.Add(job);
                        }
                    }
                    round = filtered;
                }

                if (round.Count > 0)
                {
                    sendResult = await _dispatcher.SendMultiDeviceAsync(round, ct).ConfigureAwait(false);
                    mismatch = sendResult.IsSuccess ? sendResult.Value : null;
                }
                else
                {
                    mismatch = null;
                }
            }

            foreach (var extraJob in retiredExtraJobs)
            {
                extraJob.MarkDelivered(_timeProvider);
                await _repository.SaveAsync(extraJob, ct);
                processed++;
            }

            var delivered = sendResult.IsSuccess && mismatch == null;
            foreach (var job in round)
            {
                if (delivered)
                {
                    job.MarkDelivered(_timeProvider);
                }
                else
                {
                    var nextAttempt = OutboxRetryPolicy.CalculateNextAttempt(job.RetryCount, _timeProvider.UtcNow);
                    job.RecordFailure(nextAttempt);
                }

                await _repository.SaveAsync(job, ct).ConfigureAwait(false);
                processed++;
            }

            if (!delivered)
            {
                // Do not cascade deferred jobs into a failing round; they retry on their own schedule.
                foreach (var job in deferred)
                {
                    var nextAttempt = OutboxRetryPolicy.CalculateNextAttempt(job.RetryCount, _timeProvider.UtcNow);
                    job.RecordFailure(nextAttempt);
                    await _repository.SaveAsync(job, ct).ConfigureAwait(false);
                    processed++;
                }
                break;
            }

            remaining = deferred;
        }

        return processed;
    }
}
