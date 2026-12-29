using System.ComponentModel;
using Percolator.Application.Delivery.Events;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Delivery;

public enum OutboxPayloadKind
{
    PreEncryptedEnvelope = 0,
    PairwisePlaintext = 1
}

public sealed class OutboxJob : AggregateRoot<Guid>
{
    public const int DefaultMaxAttempts = 5;

    public override Guid Id { get; }
    public ChannelId ChannelId { get; }
    public PublicIdentityId OwnerIdentityId { get; }
    public DeviceId SenderDeviceId { get; }
    public PublicIdentityId? RecipientIdentityId { get; }

    /// <summary>
    /// Target device for per-device 1:1 fan-out jobs; <c>null</c> for group broadcasts (one MRM job)
    /// and account-level <see cref="OutboxPayloadKind.PairwisePlaintext"/> jobs.
    /// </summary>
    public DeviceId? RecipientDeviceId { get; }
    public OutboxPayloadKind PayloadKind { get; }
    public DeliveryRoute Route { get; private set; }
    public ReadOnlyMemory<byte> Payload { get; }
    public OutboxStatus Status { get; private set; }
    public int RetryCount { get; private set; }
    public int MaxAttempts { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset? NextAttemptAtUtc { get; private set; }

    private readonly Dictionary<DeviceId, (RegistrationId RegistrationId, ReadOnlyMemory<byte> WireBytes)> _cachedDevicePayloads = new();
    public IReadOnlyDictionary<DeviceId, (RegistrationId RegistrationId, ReadOnlyMemory<byte> WireBytes)> CachedDevicePayloads => _cachedDevicePayloads;

    private OutboxJob(
        Guid id,
        ChannelId channelId,
        PublicIdentityId ownerIdentityId,
        DeviceId senderDeviceId,
        PublicIdentityId? recipientIdentityId,
        DeviceId? recipientDeviceId,
        DeliveryRoute route,
        ReadOnlyMemory<byte> payload,
        DateTimeOffset createdAtUtc,
        int maxAttempts = DefaultMaxAttempts,
        OutboxPayloadKind payloadKind = OutboxPayloadKind.PreEncryptedEnvelope)
    {
        Id = id;
        ChannelId = channelId;
        OwnerIdentityId = ownerIdentityId;
        SenderDeviceId = senderDeviceId;
        RecipientIdentityId = recipientIdentityId;
        RecipientDeviceId = recipientDeviceId;
        PayloadKind = payloadKind;
        Route = route;
        Payload = payload;
        Status = OutboxStatus.Pending;
        RetryCount = 0;
        MaxAttempts = maxAttempts;
        CreatedAtUtc = createdAtUtc;
        NextAttemptAtUtc = createdAtUtc;
    }

    public static DomainResult<OutboxJob> Create(
        ChannelId channelId,
        PublicIdentityId ownerIdentityId,
        DeviceId senderDeviceId,
        PublicIdentityId? recipientIdentityId,
        DeviceId? recipientDeviceId,
        DeliveryRoute route,
        ReadOnlyMemory<byte> payload,
        IDateTimeProvider timeProvider,
        int maxAttempts = DefaultMaxAttempts,
        Guid? id = null,
        OutboxPayloadKind payloadKind = OutboxPayloadKind.PreEncryptedEnvelope)
    {
        var job = new OutboxJob(
            id ?? Guid.NewGuid(),
            channelId,
            ownerIdentityId,
            senderDeviceId,
            recipientIdentityId,
            recipientDeviceId,
            route,
            payload,
            timeProvider.UtcNow,
            maxAttempts,
            payloadKind);

        return DomainResult<OutboxJob>.Success(job);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static OutboxJob Rehydrate(
        Guid id,
        ChannelId channelId,
        PublicIdentityId ownerIdentityId,
        DeviceId senderDeviceId,
        PublicIdentityId? recipientIdentityId,
        DeviceId? recipientDeviceId,
        DeliveryRoute route,
        ReadOnlyMemory<byte> payload,
        OutboxStatus status,
        int retryCount,
        int maxAttempts,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? nextAttemptAtUtc,
        OutboxPayloadKind payloadKind = OutboxPayloadKind.PreEncryptedEnvelope,
        IReadOnlyDictionary<DeviceId, (RegistrationId RegistrationId, ReadOnlyMemory<byte> WireBytes)>? cachedDevicePayloads = null)
    {
        if (id == Guid.Empty) throw new ArgumentException("OutboxJob ID cannot be empty.", nameof(id));
        if (!channelId.IsValid) throw new ArgumentException("ChannelId cannot be empty.", nameof(channelId));
        if (!ownerIdentityId.IsValid) throw new ArgumentException("OwnerIdentityId cannot be empty.", nameof(ownerIdentityId));
        if (maxAttempts <= 0) throw new ArgumentException("Max attempts must be positive.", nameof(maxAttempts));
        if (retryCount < 0) throw new ArgumentException("Retry count cannot be negative.", nameof(retryCount));

        var job = new OutboxJob(id, channelId, ownerIdentityId, senderDeviceId, recipientIdentityId, recipientDeviceId, route, payload, createdAtUtc, maxAttempts, payloadKind)
        {
            Status = status,
            RetryCount = retryCount,
            NextAttemptAtUtc = nextAttemptAtUtc
        };
        if (cachedDevicePayloads != null)
        {
            foreach (var (deviceId, entry) in cachedDevicePayloads)
            {
                job._cachedDevicePayloads[deviceId] = entry;
            }
        }
        return job;
    }

    public void SetCachedDevicePayload(DeviceId deviceId, RegistrationId registrationId, ReadOnlyMemory<byte> wireBytes)
    {
        _cachedDevicePayloads[deviceId] = (registrationId, wireBytes);
    }

    public void RemoveCachedDevicePayload(DeviceId deviceId)
    {
        _cachedDevicePayloads.Remove(deviceId);
    }

    public void RebindRoute(DeliveryRoute newRoute)
    {
        Route = newRoute;
    }

    public DomainResult PauseForDormancy(IDateTimeProvider timeProvider)
    {
        if (Status == OutboxStatus.Delivered)
        {
            return DomainResult.Success();
        }

        Status = OutboxStatus.PausedDormant;
        AddDomainEvent(new OutboxJobPausedEvent(Id, OwnerIdentityId, timeProvider.UtcNow));
        return DomainResult.Success();
    }

    public DomainResult ResumeFromDormancy()
    {
        if (Status == OutboxStatus.PausedDormant)
        {
            Status = OutboxStatus.Pending;
        }

        return DomainResult.Success();
    }

    public void MarkInFlight()
    {
        Status = OutboxStatus.InFlight;
    }

    public DomainResult MarkDelivered(IDateTimeProvider timeProvider)
    {
        Status = OutboxStatus.Delivered;
        _cachedDevicePayloads.Clear();
        AddDomainEvent(new OutboxJobDeliveredEvent(Id, timeProvider.UtcNow));
        return DomainResult.Success();
    }

    /// <summary>
    /// Releases a claimed job back to <see cref="OutboxStatus.Pending"/> with a short
    /// re-check time without consuming retry budget — used when the job must yield to
    /// other outbox work (e.g. group fanout waiting for pending SKDM pairwise jobs).
    /// </summary>
    public void Defer(DateTimeOffset nextAttemptAtUtc)
    {
        Status = OutboxStatus.Pending;
        NextAttemptAtUtc = nextAttemptAtUtc;
    }

    public void RecordFailure(DateTimeOffset nextRetryUtc)
    {
        RetryCount++;
        if (RetryCount >= MaxAttempts)
        {
            Status = OutboxStatus.Failed;
            NextAttemptAtUtc = null;
        }
        else
        {
            Status = OutboxStatus.Pending;
            NextAttemptAtUtc = nextRetryUtc;
        }
    }
}
