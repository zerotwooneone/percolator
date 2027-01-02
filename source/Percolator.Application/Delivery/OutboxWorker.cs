using Microsoft.Extensions.Logging;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Egress;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;

namespace Percolator.Application.Delivery;

/// <summary>
/// Drains due outbox jobs onto the transport with Signal-parity mismatch healing and retry:
/// <list type="bullet">
/// <item><see cref="OutboxPayloadKind.PairwisePlaintext"/> 1:1 jobs encrypt per-device at drain
/// time via <see cref="IPairwiseDeviceEncryptor"/> (reusing cached ciphertexts for unchanged
/// devices and packing newly discovered <c>Missing</c> or reset <c>Stale</c> devices as 0-RTT
/// <c>PreKey</c> envelopes) across up to 3 atomic mismatch-heal attempts.</item>
/// <item><see cref="DeliveryRouteType.RelayedGroup"/> MRM jobs heal per-recipient mismatches,
/// redistribute SKDMs to newly added devices, and re-seal across up to 3 attempts.</item>
/// <item>Pre-encrypted per-device 1:1 jobs (e.g. standalone handshakes) batch per
/// (owner, recipient, relay) and dispatch atomically.</item>
/// </list>
/// </summary>
public sealed class OutboxWorker
{
    private const int MaxMismatchAttempts = 3;
    private const int GroupJobDeferDelayMs = 300;

    private readonly IOutboxRepository _repository;
    private readonly ITransportDispatcher _dispatcher;
    private readonly IDateTimeProvider _timeProvider;
    private readonly MismatchedDeviceHealer _healer;
    private readonly IPairwiseDeviceEncryptor _pairwiseEncryptor;
    private readonly IPeerDeviceRegistrationStore _deviceStore;
    private readonly IGroupKeyDistributionService _groupKeyDistributionService;
    private readonly ILogger<OutboxWorker> _logger;

    public OutboxWorker(
        IOutboxRepository repository,
        ITransportDispatcher dispatcher,
        IDateTimeProvider timeProvider,
        MismatchedDeviceHealer healer,
        IPairwiseDeviceEncryptor pairwiseEncryptor,
        IPeerDeviceRegistrationStore deviceStore,
        IGroupKeyDistributionService groupKeyDistributionService,
        ILogger<OutboxWorker> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _healer = healer ?? throw new ArgumentNullException(nameof(healer));
        _pairwiseEncryptor = pairwiseEncryptor ?? throw new ArgumentNullException(nameof(pairwiseEncryptor));
        _deviceStore = deviceStore ?? throw new ArgumentNullException(nameof(deviceStore));
        _groupKeyDistributionService = groupKeyDistributionService ?? throw new ArgumentNullException(nameof(groupKeyDistributionService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<int> ProcessBatchAsync(int batchSize = 50, CancellationToken ct = default)
    {
        var dueJobs = await _repository.ClaimDuePendingJobsAsync(batchSize, Guid.NewGuid().ToString("N"), TimeSpan.FromMinutes(1), ct);
        int processedCount = 0;

        var oneToOnePreEncryptedGroups = new Dictionary<(Domain.Identities.PublicIdentityId Owner, Domain.Identities.PublicIdentityId Recipient, string Relay), List<OutboxJob>>();
        var pairwisePlaintextJobs = new List<OutboxJob>();
        var groupJobs = new List<OutboxJob>();
        var individualJobs = new List<OutboxJob>();

        foreach (var job in dueJobs)
        {
            if (job.Route.Type == DeliveryRouteType.RelayedOneToOne &&
                job.PayloadKind == OutboxPayloadKind.PairwisePlaintext &&
                job.RecipientIdentityId.HasValue)
            {
                pairwisePlaintextJobs.Add(job);
            }
            else if (job.Route.Type == DeliveryRouteType.RelayedGroup)
            {
                groupJobs.Add(job);
            }
            else if (job.Route.Type == DeliveryRouteType.RelayedOneToOne &&
                job.RecipientIdentityId.HasValue &&
                job.RecipientDeviceId.HasValue)
            {
                var key = (job.OwnerIdentityId, job.RecipientIdentityId.Value, job.Route.RelayEndpoint.Value);
                if (!oneToOnePreEncryptedGroups.TryGetValue(key, out var list))
                {
                    list = [];
                    oneToOnePreEncryptedGroups[key] = list;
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

        foreach (var group in oneToOnePreEncryptedGroups.Values)
        {
            if (ct.IsCancellationRequested) break;
            processedCount += await ProcessMultiDeviceGroupAsync(group, ct).ConfigureAwait(false);
        }

        foreach (var job in pairwisePlaintextJobs)
        {
            if (ct.IsCancellationRequested) break;
            await ProcessPairwisePlaintextJobAsync(job, ct).ConfigureAwait(false);
            processedCount++;
        }

        foreach (var job in groupJobs)
        {
            if (ct.IsCancellationRequested) break;
            await ProcessGroupMrmJobAsync(job, ct).ConfigureAwait(false);
            processedCount++;
        }

        return processedCount;
    }

    private async Task ProcessPairwisePlaintextJobAsync(OutboxJob job, CancellationToken ct)
    {
        IReadOnlyDictionary<DeviceId, PreKeyBundle>? healedBundles = null;
        bool delivered = false;
        DomainError? failure = null;

        for (int attempt = 0; attempt < MaxMismatchAttempts; attempt++)
        {
            if (ct.IsCancellationRequested) break;

            var encryptResult = await _pairwiseEncryptor.EncryptForTargetDevicesAsync(job, healedBundles, ct).ConfigureAwait(false);
            if (encryptResult.IsFailure)
            {
                failure = encryptResult.Error;
                break;
            }

            // Persist stepped per-device ciphertexts before network I/O so transient outages
            // reuse the exact same ciphertexts without Double Ratchet counter gaps.
            await _repository.SaveAsync(job, ct).ConfigureAwait(false);

            var sendResult = await _dispatcher.SendMultiDeviceAsync(new[] { job }, ct).ConfigureAwait(false);
            if (sendResult.IsFailure)
            {
                failure = sendResult.Error;
                break;
            }

            var mismatch = sendResult.Value;
            if (mismatch == null)
            {
                delivered = true;
                break;
            }

            // Atomic rejection (0 writes on relay): invalidate Extra & Stale cached ciphertexts,
            // heal device set without enqueuing separate empty handshake jobs, and loop back so
            // Missing & Stale devices receive this triggering payload as 0-RTT PreKey envelopes.
            foreach (var extra in mismatch.ExtraDevices)
            {
                job.RemoveCachedDevicePayload(extra);
            }
            foreach (var stale in mismatch.StaleDevices)
            {
                job.RemoveCachedDevicePayload(stale);
            }

            var groupChannelId = job.Route.TargetDeliveryToken == null ? (Domain.Channels.ValueObjects.ChannelId?)job.ChannelId : null;
            healedBundles = await _healer.HealAsync(
                job.OwnerIdentityId,
                mismatch,
                job.Route.RelayEndpoint,
                job.Route.RelayIdentityId,
                groupChannelId: groupChannelId,
                establishEmptySessionForMissing: false,
                ct: ct).ConfigureAwait(false);
        }

        if (delivered)
        {
            job.MarkDelivered(_timeProvider);
        }
        else if (failure?.Code == DomainErrorCodes.ContactTeardown)
        {
            // Terminal: peer delete/block already removed this row — persisting here
            // would resurrect the deleted OpsOutboxJobs row with its plaintext payload.
            _logger.LogInformation(
                "Pairwise outbox job {JobId} for channel {ChannelId} dropped: recipient contact/channel was deleted or blocked.",
                job.Id, job.ChannelId);
            return;
        }
        else
        {
            var nextAttempt = OutboxRetryPolicy.CalculateNextAttempt(job.RetryCount, _timeProvider.UtcNow);
            job.RecordFailure(nextAttempt);
            _logger.LogWarning(
                "Pairwise outbox job {JobId} for channel {ChannelId} failed (attempt {RetryCount}, next at {NextAttempt}): {Reason}",
                job.Id, job.ChannelId, job.RetryCount, nextAttempt,
                failure?.ToString() ?? "device-mismatch unresolved after maximum heal attempts");
        }

        await _repository.SaveAsync(job, ct).ConfigureAwait(false);
    }

    private async Task ProcessGroupMrmJobAsync(OutboxJob job, CancellationToken ct)
    {
        // Pairwise jobs on a group channel are group control traffic (SKDMs). A
        // RelayedGroup fanout must not overtake in-flight SKDMs or recipients
        // see the ciphertext before the key — Signal's pre-fanout delivery guarantee.
        // Bounded: jobs already in retry backoff no longer block (the member may be
        // permanently unreachable) — a late key is recovered by ingress spool/replay.
        if (await _repository.HasPendingPairwiseJobsForChannelAsync(job.OwnerIdentityId, job.ChannelId, ct).ConfigureAwait(false))
        {
            job.Defer(_timeProvider.UtcNow.AddMilliseconds(GroupJobDeferDelayMs));
            await _repository.SaveAsync(job, ct).ConfigureAwait(false);
            return;
        }

        bool delivered = false;
        bool redistributed = false;

        for (int attempt = 0; attempt < MaxMismatchAttempts; attempt++)
        {
            if (ct.IsCancellationRequested) break;

            var sendResult = await _dispatcher.SendGroupAsync(job, ct).ConfigureAwait(false);
            if (sendResult.IsFailure)
            {
                break;
            }

            var outcome = sendResult.Value!;
            foreach (var unregPeerId in outcome.UnregisteredRecipientIds)
            {
                var staleMap = await _deviceStore.GetDeviceMapAsync(job.OwnerIdentityId, unregPeerId, job.Route.RelayIdentityId, ct).ConfigureAwait(false);
                foreach (var devId in staleMap.Keys)
                {
                    await _deviceStore.RemoveAsync(job.OwnerIdentityId, unregPeerId, job.Route.RelayIdentityId, devId, ct).ConfigureAwait(false);
                }
            }

            if (outcome.MismatchedRecipients.Count == 0)
            {
                delivered = true;
                break;
            }

            foreach (var mismatch in outcome.MismatchedRecipients)
            {
                await _healer.HealAsync(
                    job.OwnerIdentityId,
                    mismatch,
                    job.Route.RelayEndpoint,
                    job.Route.RelayIdentityId,
                    groupChannelId: job.ChannelId,
                    establishEmptySessionForMissing: false,
                    ct: ct).ConfigureAwait(false);

                foreach (var addedDevice in mismatch.MissingDevices.Concat(mismatch.StaleDevices))
                {
                    var redistribute = await _groupKeyDistributionService.RedistributeSenderKeyAsync(
                        job.ChannelId,
                        job.OwnerIdentityId,
                        mismatch.TargetIdentityId,
                        addedDevice,
                        ct).ConfigureAwait(false);
                    if (redistribute.IsSuccess)
                    {
                        // SKDM was enqueued — defer so it drains before the resend,
                        // otherwise the retried fanout races the key it depends on.
                        redistributed = true;
                    }
                    else
                    {
                        _logger.LogWarning(
                            "Sender-key redistribution for group job {JobId} to peer {PeerId} device {DeviceId} failed: {Error}",
                            job.Id, mismatch.TargetIdentityId, addedDevice, redistribute.Error);
                    }
                }
            }

            if (redistributed)
            {
                break;
            }
        }

        if (delivered)
        {
            job.MarkDelivered(_timeProvider);
        }
        else if (redistributed)
        {
            job.Defer(_timeProvider.UtcNow.AddMilliseconds(GroupJobDeferDelayMs));
        }
        else
        {
            var nextAttempt = OutboxRetryPolicy.CalculateNextAttempt(job.RetryCount, _timeProvider.UtcNow);
            job.RecordFailure(nextAttempt);
        }

        await _repository.SaveAsync(job, ct).ConfigureAwait(false);
    }

    private async Task<int> ProcessMultiDeviceGroupAsync(List<OutboxJob> jobs, CancellationToken ct)
    {
        var processed = 0;
        var remaining = new List<OutboxJob>(jobs);

        while (remaining.Count > 0)
        {
            if (ct.IsCancellationRequested) break;

            var round = new List<OutboxJob>();
            var seenDevices = new HashSet<DeviceId>();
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
                var sample = round[0];
                await _healer.HealAsync(sample.OwnerIdentityId, mismatch, sample.Route.RelayEndpoint, sample.Route.RelayIdentityId, ct: ct).ConfigureAwait(false);

                if (mismatch.ExtraDevices.Count > 0)
                {
                    var extraSet = new HashSet<DeviceId>(mismatch.ExtraDevices);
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
