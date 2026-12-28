using Microsoft.Extensions.Logging;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Application.Delivery;

/// <summary>
/// Persist-then-ack mailbox drain (DEC-PENDING-INGRESS-SPOOL). An envelope is ACKed
/// to the relay only after it is durably written to the local pending-ingress spool,
/// so a crash between relay delivery and local processing replays instead of dropping
/// the message — relay redelivery dedupes on (OwnerIdentityId, RelayIdentityId, QueueId).
/// Processing is idempotent: terminal outcomes (success, deterministic domain
/// rejection, expiry, self-echo, unwrappable envelope) delete the spool row;
/// transient exceptions record a failure and retain the row for retry up to
/// <see cref="MaxAttempts"/>.
/// </summary>
public sealed class MailboxDrainService
{
    public const int MaxAttempts = 5;

    /// <summary>
    /// Ingress failures that can self-heal once roster or sender-key state catches up —
    /// retained in the spool instead of dead-lettered; the drain replays them when
    /// <c>GroupRosterSynchronizedApplicationEvent</c> signals the lag has resolved.
    /// </summary>
    private static readonly HashSet<string> RetriableIngressErrorCodes = new(StringComparer.Ordinal)
    {
        DomainErrorCodes.SenderNotMember,
        DomainErrorCodes.UnauthorizedGroup,
        DomainErrorCodes.SenderKeyMissing,
    };

    private readonly IPendingIngressStore _pendingStore;
    private readonly ISealedEnvelopeUnwrapper _unwrapper;
    private readonly IInboundIngressPipeline _ingress;
    private readonly IPreKeyMaintenanceService _preKeyMaintenance;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly PendingIngressProcessingCoordinator _processingCoordinator;
    private readonly ILogger<MailboxDrainService> _logger;

    public MailboxDrainService(
        IPendingIngressStore pendingStore,
        ISealedEnvelopeUnwrapper unwrapper,
        IInboundIngressPipeline ingress,
        IPreKeyMaintenanceService preKeyMaintenance,
        IDateTimeProvider timeProvider,
        ILocalDeviceContext localDeviceContext,
        PendingIngressProcessingCoordinator processingCoordinator,
        ILogger<MailboxDrainService> logger)
    {
        _pendingStore = pendingStore ?? throw new ArgumentNullException(nameof(pendingStore));
        _unwrapper = unwrapper ?? throw new ArgumentNullException(nameof(unwrapper));
        _ingress = ingress ?? throw new ArgumentNullException(nameof(ingress));
        _preKeyMaintenance = preKeyMaintenance ?? throw new ArgumentNullException(nameof(preKeyMaintenance));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _processingCoordinator = processingCoordinator ?? throw new ArgumentNullException(nameof(processingCoordinator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Live-path receive: spool → ack → process. An <see cref="IPendingIngressStore.UpsertAsync"/>
    /// exception propagates without ACKing so the relay redelivers; an ACK failure leaves the
    /// row spooled (dedup makes the redelivery upsert a no-op) and returns the failure so the
    /// scheduler can reconnect.
    /// </summary>
    public async Task<DomainResult> ReceiveAsync(
        MailboxDrainTarget target,
        QueuedMailboxEnvelope queued,
        IMailboxStreamSession session,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(session);

        var mailboxAge = _timeProvider.UtcNow - queued.Envelope.EnqueuedAtUtc;
        _logger.LogInformation(
            "Mailbox envelope {QueueId} received for owner {OwnerId} on relay {RelayId} after {MailboxAgeMs}ms in relay queue",
            queued.QueueId.Value, target.OwnerIdentityId.Value, target.RelayIdentityId.Value, (long)mailboxAge.TotalMilliseconds);

        // Spool-write and processing hold the per-target gate so a concurrent
        // ReplayPendingAsync cannot snapshot-then-process the same row.
        using var gate = await _processingCoordinator
            .AcquireAsync(target.OwnerIdentityId, target.RelayIdentityId, session.LocalDeviceId, ct)
            .ConfigureAwait(false);

        var record = await _pendingStore.UpsertAsync(target.OwnerIdentityId, target.RelayIdentityId, session.LocalDeviceId, queued, ct)
            .ConfigureAwait(false);

        var ack = await session.AcknowledgeAsync(queued.QueueId, ct).ConfigureAwait(false);
        if (ack.IsFailure)
        {
            return ack;
        }

        return await ProcessPersistedAsync(target, record, session.LocalDeviceId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Startup/reconnect path: replays the owner's persisted spool in receive order.
    /// Returns the number of records resolved (processed, expired, or terminally
    /// dropped); records retained for retry are not counted.
    /// </summary>
    public async Task<DomainResult<int>> ReplayPendingAsync(
        MailboxDrainTarget target,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        // List + process inside the per-target gate: a live ReceiveAsync must wait
        // for the replay pass rather than double-processing a snapshotted row.
        using var gate = await _processingCoordinator
            .AcquireAsync(target.OwnerIdentityId, target.RelayIdentityId, _localDeviceContext.LocalDeviceId, ct)
            .ConfigureAwait(false);

        IReadOnlyList<PendingIngressRecord> pending;
        try
        {
            pending = await _pendingStore.ListByTargetAsync(target.OwnerIdentityId, target.RelayIdentityId, _localDeviceContext.LocalDeviceId, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return DomainResult<int>.Failure(
                new DomainError("PENDING_INGRESS_LIST_FAILED", ex.Message));
        }

        var resolved = 0;
        foreach (var record in pending)
        {
            // Replays have no live stream; the spool is per-(owner, relay, device), so fall
            // back to the running device's identity for recipient-device threading.
            var result = await ProcessPersistedAsync(target, record, _localDeviceContext.LocalDeviceId, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                resolved++;
            }
        }

        return DomainResult<int>.Success(resolved);
    }

    /// <summary>
    /// Resolves one spooled envelope. Returns <see cref="DomainResult.Success"/> when the
    /// record left the spool — including dead-letter drops at <see cref="MaxAttempts"/>;
    /// returns a failure when the row was retained for retry.
    /// </summary>
    private async Task<DomainResult> ProcessPersistedAsync(
        MailboxDrainTarget target,
        PendingIngressRecord record,
        Domain.Identities.ValueObjects.DeviceId recipientDeviceId,
        CancellationToken ct)
    {
        var ownerId = target.OwnerIdentityId;
        var queueId = record.QueueId;

        // Re-read inside the gate: the caller's record may be a pre-lock snapshot —
        // if the row is gone, the other path already resolved it.
        var current = await _pendingStore.GetAsync(ownerId, target.RelayIdentityId, queueId, ct).ConfigureAwait(false);
        if (current == null)
        {
            return DomainResult.Success();
        }

        record = current;
        var envelope = record.Queued.Envelope;

        if (envelope.ExpiresAtUtc <= _timeProvider.UtcNow)
        {
            await _pendingStore.DeleteAsync(ownerId, target.RelayIdentityId, queueId, ct).ConfigureAwait(false);
            return DomainResult.Success();
        }

        var unwrap = _unwrapper.Unwrap(envelope, ownerId, target.Endpoint);
        if (unwrap.IsFailure)
        {
            _logger.LogWarning(
                "Dropping malformed mailbox envelope {QueueId} for owner {OwnerId}: {ErrorCode} {ErrorDescription}",
                queueId.Value, ownerId.Value, unwrap.Error.Code, unwrap.Error.Description);
            await _pendingStore.DeleteAsync(ownerId, target.RelayIdentityId, queueId, ct).ConfigureAwait(false);
            return DomainResult.Success();
        }

        // Thread relay provenance from the trusted local drain target onto EVERY unwrapped
        // envelope so per-relay ratchet sessions, device registrations, and pairwise locks
        // are scoped consistently. The endpoint is the node's own linked relay, not an
        // untrusted peer-supplied field.
        var inbound = unwrap.Value with
        {
            RelayEndpoint = target.Endpoint,
            RelayIdentityId = target.RelayIdentityId,
            RecipientDeviceId = unwrap.Value.RecipientDeviceId ?? recipientDeviceId
        };

        if (inbound.SenderIdentityId == ownerId)
        {
            await _pendingStore.DeleteAsync(ownerId, target.RelayIdentityId, queueId, ct).ConfigureAwait(false);
            return DomainResult.Success();
        }

        DomainResult ingressResult;
        try
        {
            ingressResult = await _ingress.ProcessInboundAsync(inbound, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (record.Attempts + 1 >= MaxAttempts)
            {
                _logger.LogError(ex,
                    "Dropping mailbox envelope {QueueId} for owner {OwnerId} after {MaxAttempts} failed attempts",
                    queueId.Value, ownerId.Value, MaxAttempts);
                await _pendingStore.DeleteAsync(ownerId, target.RelayIdentityId, queueId, ct).ConfigureAwait(false);
                return DomainResult.Success();
            }

            _logger.LogWarning(ex,
                "Mailbox envelope {QueueId} for owner {OwnerId} failed attempt {Attempt}/{MaxAttempts}; retained for retry",
                queueId.Value, ownerId.Value, record.Attempts + 1, MaxAttempts);

            var transientError = new DomainError("INGRESS_TRANSIENT_FAILURE", ex.Message);
            await _pendingStore.RecordTransientFailureAsync(ownerId, target.RelayIdentityId, queueId, transientError, ct)
                .ConfigureAwait(false);

            return DomainResult.Failure(transientError);
        }

        if (ingressResult.IsFailure)
        {
            var ingressError = ingressResult.Error!;
            if (RetriableIngressErrorCodes.Contains(ingressError.Code) && record.Attempts + 1 < MaxAttempts)
            {
                _logger.LogWarning(
                    "Mailbox envelope {QueueId} for owner {OwnerId} hit retriable ingress lag {ErrorCode} (attempt {Attempt}/{MaxAttempts}); retained in spool",
                    queueId.Value, ownerId.Value, ingressError.Code, record.Attempts + 1, MaxAttempts);
                await _pendingStore.RecordTransientFailureAsync(ownerId, target.RelayIdentityId, queueId, ingressError, ct)
                    .ConfigureAwait(false);
                return DomainResult.Failure(ingressError);
            }

            _logger.LogWarning(
                "Dropping rejected mailbox envelope {QueueId} for owner {OwnerId}: {ErrorCode} {ErrorDescription}",
                queueId.Value, ownerId.Value, ingressError.Code, ingressError.Description);
            await _pendingStore.DeleteAsync(ownerId, target.RelayIdentityId, queueId, ct).ConfigureAwait(false);
            return DomainResult.Success();
        }

        await _pendingStore.DeleteAsync(ownerId, target.RelayIdentityId, queueId, ct).ConfigureAwait(false);
        if (inbound is InboundHandshakeEnvelope { OneTimePreKeyId: not null })
        {
            _preKeyMaintenance.NotifyOneTimePreKeyConsumed(target);
        }

        return DomainResult.Success();
    }
}
