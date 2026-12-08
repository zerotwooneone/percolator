using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.Hosting;

public sealed class RelayMailboxQueue : AggregateRoot<QueueId>
{
    private sealed class DeviceMailboxAuth
    {
        public required DrainToken DrainToken { get; init; }
        public required RegistrationId RegistrationId { get; init; }
    }

    public override QueueId Id { get; }
    public PublicIdentityId RelayIdentityId { get; }

    // Account-wide UAK keyed by owner account; per-device drain/registration keyed by account-device.
    private readonly Dictionary<PublicIdentityId, DeliveryToken> _accountUaks = [];
    private readonly Dictionary<RelayDeviceAccountId, DeviceMailboxAuth> _deviceAuth = [];
    private readonly Dictionary<RelayDeviceAccountId, List<MailboxEnvelope>> _envelopesByRecipient = [];
    private readonly HashSet<EnvelopeId> _activeEnvelopeIds = [];

    public IReadOnlyCollection<MailboxEnvelope> Envelopes =>
        _envelopesByRecipient.SelectMany(kv => kv.Value).ToList().AsReadOnly();

    public int TotalCount => _envelopesByRecipient.Values.Sum(list => list.Count);

    public RelayMailboxQueue(PublicIdentityId relayIdentityId, QueueId? id = null)
    {
        Id = id ?? QueueId.New();
        RelayIdentityId = relayIdentityId;
    }

    /// <summary>
    /// Registers (or re-registers) a device mailbox. The account-wide UAK is overwritten when
    /// another device of the same owner account is already registered, so profile-key rotation
    /// propagates cleanly across all of the owner's devices.
    /// </summary>
    public void RegisterRecipient(
        RelayDeviceAccountId account,
        DeliveryToken uak,
        DrainToken drainToken,
        RegistrationId registrationId)
    {
        ArgumentNullException.ThrowIfNull(uak);
        ArgumentNullException.ThrowIfNull(drainToken);
        _accountUaks[account.OwnerIdentityId] = uak;
        _deviceAuth[account] = new DeviceMailboxAuth
        {
            DrainToken = drainToken,
            RegistrationId = registrationId
        };
    }

    /// <summary>
    /// Removes a device mailbox registration and any queued envelopes for it.
    /// </summary>
    public void UnregisterRecipient(RelayDeviceAccountId account)
    {
        if (_deviceAuth.Remove(account) && _envelopesByRecipient.Remove(account, out var removed))
        {
            foreach (var envelope in removed)
            {
                _activeEnvelopeIds.Remove(envelope.Id);
            }
        }
        else
        {
            _envelopesByRecipient.Remove(account);
        }
    }

    /// <summary>
    /// Gets the registered device set (device → registration id) for an owner account.
    /// </summary>
    public IReadOnlyDictionary<DeviceId, RegistrationId> GetRegisteredDevices(PublicIdentityId ownerIdentityId)
    {
        return _deviceAuth
            .Where(kv => kv.Key.OwnerIdentityId == ownerIdentityId)
            .ToDictionary(kv => kv.Key.DeviceId, kv => kv.Value.RegistrationId);
    }

    /// <summary>
    /// Legacy single-envelope enqueue. Validates the account-wide UAK and stores the envelope
    /// for the envelope's recipient account-device.
    /// </summary>
    public DomainResult Enqueue(
        MailboxEnvelope envelope,
        DeliveryToken presentedToken,
        IDateTimeProvider timeProvider,
        PurgePolicy? policy = null)
    {
        var effectivePolicy = policy ?? PurgePolicy.Default;
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (!envelope.Id.IsValid)
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_ENVELOPE_ID",
                "Mailbox envelope must have a valid non-empty identifier."));
        }

        if (_activeEnvelopeIds.Contains(envelope.Id))
        {
            return DomainResult.Failure(new DomainError(
                "DUPLICATE_ENVELOPE_ID",
                "An envelope with this identifier is already queued."));
        }

        if (envelope.ExpiresAtUtc <= timeProvider.UtcNow)
        {
            return DomainResult.Failure(new DomainError(
                "ENVELOPE_EXPIRED",
                "Cannot enqueue an envelope that has already expired."));
        }

        if (envelope.Ciphertext.Length > effectivePolicy.MaxEnvelopeSizeBytes)
        {
            return DomainResult.Failure(new DomainError(
                "ENVELOPE_TOO_LARGE",
                $"Envelope ciphertext size of {envelope.Ciphertext.Length} bytes exceeds maximum allowed limit of {effectivePolicy.MaxEnvelopeSizeBytes} bytes."));
        }

        if (presentedToken == null ||
            !_accountUaks.TryGetValue(envelope.Recipient.OwnerIdentityId, out var uak) ||
            !uak.Equals(presentedToken) ||
            !_deviceAuth.ContainsKey(envelope.Recipient))
        {
            return DomainResult.Failure(new DomainError(
                "UNAUTHORIZED_DELIVERY_TOKEN",
                "The presented delivery token is invalid or not authorized for this recipient mailbox."));
        }

        if (TotalCount >= effectivePolicy.MaxRetainedEnvelopes)
        {
            PurgeExpired(timeProvider);

            if (TotalCount >= effectivePolicy.MaxRetainedEnvelopes)
            {
                return DomainResult.Failure(new DomainError(
                    "MAILBOX_QUOTA_EXCEEDED",
                    $"Relay mailbox queue reached maximum capacity of {effectivePolicy.MaxRetainedEnvelopes} envelopes."));
            }
        }

        if (!_envelopesByRecipient.TryGetValue(envelope.Recipient, out var recipientQueue))
        {
            recipientQueue = [];
            _envelopesByRecipient[envelope.Recipient] = recipientQueue;
        }

        recipientQueue.Add(envelope);
        _activeEnvelopeIds.Add(envelope.Id);
        return DomainResult.Success();
    }

    /// <summary>
    /// Atomic multi-device enqueue. Validates the account-wide UAK and compares the
    /// sender-supplied (DeviceId, RegistrationId) map against every registered device of the
    /// target account. Returns a MismatchedDeviceSet with zero partial writes on any mismatch
    /// (missing, extra, or stale devices).
    /// </summary>
    public DomainResult<MismatchedDeviceSet?> EnqueueMultiDevice(
        PublicIdentityId targetIdentityId,
        IReadOnlyDictionary<DeviceId, (RegistrationId RegistrationId, MailboxEnvelope Envelope)> deviceEnvelopes,
        DeliveryToken presentedToken,
        IDateTimeProvider timeProvider,
        PurgePolicy? policy = null)
    {
        var effectivePolicy = policy ?? PurgePolicy.Default;
        ArgumentNullException.ThrowIfNull(deviceEnvelopes);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (presentedToken == null ||
            !_accountUaks.TryGetValue(targetIdentityId, out var uak) ||
            !uak.Equals(presentedToken))
        {
            return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                "UNAUTHORIZED_DELIVERY_TOKEN",
                "The presented delivery token is invalid or not authorized for this recipient."));
        }

        var registered = GetRegisteredDevices(targetIdentityId);

        var missing = registered.Keys
            .Where(deviceId => !deviceEnvelopes.ContainsKey(deviceId))
            .OrderBy(d => d.Value)
            .ToList();
        var extra = deviceEnvelopes.Keys
            .Where(deviceId => !registered.ContainsKey(deviceId))
            .OrderBy(d => d.Value)
            .ToList();
        var stale = deviceEnvelopes
            .Where(kv => registered.TryGetValue(kv.Key, out var regId) && regId != kv.Value.RegistrationId)
            .Select(kv => kv.Key)
            .OrderBy(d => d.Value)
            .ToList();

        if (missing.Count > 0 || extra.Count > 0 || stale.Count > 0)
        {
            // Atomic failure: zero partial writes.
            return DomainResult<MismatchedDeviceSet?>.Success(
                new MismatchedDeviceSet(targetIdentityId, missing, extra, stale));
        }

        // Prevalidate every envelope before writing anything — a multi-device enqueue commits
        // all envelopes or none at all.
        var batchIds = new HashSet<EnvelopeId>();
        foreach (var kv in deviceEnvelopes)
        {
            var envelope = kv.Value.Envelope;

            if (envelope.Recipient.OwnerIdentityId != targetIdentityId ||
                envelope.Recipient.DeviceId != kv.Key)
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "ENVELOPE_RECIPIENT_MISMATCH",
                    "Envelope recipient does not match the target account-device it is keyed under."));
            }

            if (!envelope.Id.IsValid)
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "INVALID_ENVELOPE_ID",
                    "Mailbox envelope must have a valid non-empty identifier."));
            }

            if (!batchIds.Add(envelope.Id) || _activeEnvelopeIds.Contains(envelope.Id))
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "DUPLICATE_ENVELOPE_ID",
                    "An envelope with this identifier is already queued."));
            }

            if (envelope.ExpiresAtUtc <= timeProvider.UtcNow)
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "ENVELOPE_EXPIRED",
                    "Cannot enqueue an envelope that has already expired."));
            }

            if (envelope.Ciphertext.Length > effectivePolicy.MaxEnvelopeSizeBytes)
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "ENVELOPE_TOO_LARGE",
                    $"Envelope ciphertext size of {envelope.Ciphertext.Length} bytes exceeds maximum allowed limit of {effectivePolicy.MaxEnvelopeSizeBytes} bytes."));
            }
        }

        // Aggregate quota: the whole batch must fit, otherwise nothing is written.
        if (TotalCount + deviceEnvelopes.Count > effectivePolicy.MaxRetainedEnvelopes)
        {
            PurgeExpired(timeProvider);

            if (TotalCount + deviceEnvelopes.Count > effectivePolicy.MaxRetainedEnvelopes)
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "MAILBOX_QUOTA_EXCEEDED",
                    $"Relay mailbox queue reached maximum capacity of {effectivePolicy.MaxRetainedEnvelopes} envelopes."));
            }
        }

        // Commit: all prevalidation passed, so writes cannot fail.
        foreach (var kv in deviceEnvelopes)
        {
            var envelope = kv.Value.Envelope;
            if (!_envelopesByRecipient.TryGetValue(envelope.Recipient, out var recipientQueue))
            {
                recipientQueue = [];
                _envelopesByRecipient[envelope.Recipient] = recipientQueue;
            }

            recipientQueue.Add(envelope);
            _activeEnvelopeIds.Add(envelope.Id);
        }

        return DomainResult<MismatchedDeviceSet?>.Success((MismatchedDeviceSet?)null);
    }

    public int PurgeExpired(IDateTimeProvider timeProvider)
    {
        var removedCount = 0;
        foreach (var token in _envelopesByRecipient.Keys.ToList())
        {
            var list = _envelopesByRecipient[token];
            var initialCount = list.Count;
            list.RemoveAll(e =>
            {
                if (e.ExpiresAtUtc <= timeProvider.UtcNow)
                {
                    _activeEnvelopeIds.Remove(e.Id);
                    return true;
                }
                return false;
            });
            removedCount += initialCount - list.Count;

            if (list.Count == 0)
            {
                _envelopesByRecipient.Remove(token);
            }
        }
        return removedCount;
    }

    /// <summary>
    /// Drains queued envelopes for a recipient device after verifying the recipient's secret
    /// drain token (constant-time via the source-generated equality). The account-wide UAK
    /// never authorizes draining.
    /// </summary>
    public DomainResult<IReadOnlyList<MailboxEnvelope>> TryDrainForToken(
        RelayDeviceAccountId account,
        DrainToken presentedDrainToken)
    {
        if (presentedDrainToken == null || !_deviceAuth.TryGetValue(account, out var auth))
        {
            return DomainResult<IReadOnlyList<MailboxEnvelope>>.Failure(new DomainError(
                "UNAUTHORIZED_DRAIN_TOKEN",
                "The presented drain token is invalid or not authorized for this recipient mailbox."));
        }

        if (!auth.DrainToken.Equals(presentedDrainToken))
        {
            return DomainResult<IReadOnlyList<MailboxEnvelope>>.Failure(new DomainError(
                "UNAUTHORIZED_DRAIN_TOKEN",
                "The presented drain token is invalid or not authorized for this recipient mailbox."));
        }

        return DomainResult<IReadOnlyList<MailboxEnvelope>>.Success(DrainInternal(account));
    }

    private IReadOnlyList<MailboxEnvelope> DrainInternal(RelayDeviceAccountId account)
    {
        if (!_envelopesByRecipient.Remove(account, out var matching) || matching.Count == 0)
        {
            return Array.Empty<MailboxEnvelope>();
        }

        foreach (var envelope in matching)
        {
            _activeEnvelopeIds.Remove(envelope.Id);
        }

        return matching;
    }
}
