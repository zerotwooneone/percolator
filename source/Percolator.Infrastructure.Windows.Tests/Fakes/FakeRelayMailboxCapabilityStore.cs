namespace Percolator.Infrastructure.Windows.Tests.Fakes;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// Minimal in-memory <see cref="IRelayMailboxCapabilityStore"/> test double keyed by
/// <see cref="RelayDeviceAccountId"/>.
/// </summary>
public sealed class FakeRelayMailboxCapabilityStore : IRelayMailboxCapabilityStore
{
    private sealed class MailboxEntry
    {
        public uint RegistrationId { get; set; } = 1u;
        public byte[] DeliveryToken { get; set; } = Array.Empty<byte>();
        public List<byte[]> AuthorizedDeliveryTokens { get; } = new();
        public byte[] DrainToken { get; set; } = Array.Empty<byte>();
        public byte[] IdentityKey { get; set; } = Array.Empty<byte>();
        public List<(RelayQueuedEnvelopeRecord Record, DateTimeOffset ExpiresAtUtc)> Envelopes { get; } = new();
        public object Lock { get; } = new();
    }

    private readonly ConcurrentDictionary<RelayDeviceAccountId, MailboxEntry> _mailboxes = new();
    private readonly IMailboxNotificationBroker? _broker;

    public FakeRelayMailboxCapabilityStore(IMailboxNotificationBroker? broker = null)
    {
        _broker = broker;
    }

    public ValueTask RegisterAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        DrainToken drainToken,
        CancellationToken ct = default)
    {
        var result = RegisterVerifiedInternal(account, deliveryToken, drainToken, null);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error.Description);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<DomainResult> RegisterVerifiedAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        DrainToken drainToken,
        DrainToken? existingDrainToken = null,
        CancellationToken ct = default)
    {
        return ValueTask.FromResult(RegisterVerifiedInternal(account, deliveryToken, drainToken, existingDrainToken));
    }

    private DomainResult RegisterVerifiedInternal(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        DrainToken drainToken,
        DrainToken? existingDrainToken,
        IdentityKey? identityKey = null)
    {
        if (!_mailboxes.ContainsKey(account))
        {
            // Mirrors the durable stores: secondary device rows may only be
            // created through LinkDeviceAsync — never by a bare registration.
            if (account.DeviceId != DeviceId.Primary)
            {
                return DomainResult.Failure(new DomainError(
                    "SECONDARY_DEVICE_REQUIRES_LINK",
                    "Secondary devices must be provisioned through LinkDevice."));
            }

            var pinnedIdentityKey = _mailboxes
                .Where(kv => kv.Key.OwnerIdentityId == account.OwnerIdentityId)
                .Select(kv => kv.Value.IdentityKey)
                .FirstOrDefault(ik => ik.Length > 0);
            if (pinnedIdentityKey != null &&
                (identityKey == null ||
                 !CryptographicOperations.FixedTimeEquals(pinnedIdentityKey, identityKey.Span)))
            {
                return DomainResult.Failure(new DomainError(
                    "MAILBOX_OWNERSHIP_MISMATCH",
                    "Cannot claim mailbox on an occupied account without the pinned account identity key."));
            }
        }

        var entry = _mailboxes.GetOrAdd(account, _ => new MailboxEntry());
        lock (entry.Lock)
        {
            if (entry.DrainToken.Length > 0)
            {
                bool drainMatches = drainToken.Length == entry.DrainToken.Length &&
                    CryptographicOperations.FixedTimeEquals(entry.DrainToken, drainToken.Span);
                bool existingMatches = existingDrainToken != null &&
                    existingDrainToken.Length == entry.DrainToken.Length &&
                    CryptographicOperations.FixedTimeEquals(entry.DrainToken, existingDrainToken.Span);
                if (!drainMatches && !existingMatches)
                {
                    bool ikMatches = identityKey != null && entry.IdentityKey.Length > 0 &&
                        CryptographicOperations.FixedTimeEquals(entry.IdentityKey, identityKey.Span);
                    if (!ikMatches)
                    {
                        return DomainResult.Failure(new DomainError(
                            "MAILBOX_OWNERSHIP_MISMATCH", "Cannot overwrite existing mailbox without valid drain token."));
                    }
                }
            }

            entry.DeliveryToken = deliveryToken.ToArray();
            entry.AuthorizedDeliveryTokens.Add(deliveryToken.ToArray());
            if (entry.AuthorizedDeliveryTokens.Count > 10)
            {
                entry.AuthorizedDeliveryTokens.RemoveAt(0);
            }
            entry.DrainToken = drainToken.ToArray();
            if (entry.IdentityKey.Length == 0 && identityKey != null)
            {
                entry.IdentityKey = identityKey.Span.ToArray();
            }
        }

        return DomainResult.Success();
    }

    public ValueTask<bool> VerifyDeliveryTokenAsync(RelayDeviceAccountId account, DeliveryToken deliveryToken, CancellationToken ct = default)
    {
        if (!_mailboxes.TryGetValue(account, out var entry))
        {
            return ValueTask.FromResult(false);
        }

        lock (entry.Lock)
        {
            if (entry.DeliveryToken.Length == deliveryToken.Length &&
                CryptographicOperations.FixedTimeEquals(entry.DeliveryToken, deliveryToken.Span))
            {
                return ValueTask.FromResult(true);
            }

            foreach (var tok in entry.AuthorizedDeliveryTokens)
            {
                if (tok.Length == deliveryToken.Length &&
                    CryptographicOperations.FixedTimeEquals(tok, deliveryToken.Span))
                {
                    return ValueTask.FromResult(true);
                }
            }
        }

        return ValueTask.FromResult(false);
    }

    public ValueTask<bool> VerifyDrainTokenAsync(RelayDeviceAccountId account, DrainToken drainToken, CancellationToken ct = default)
    {
        if (!_mailboxes.TryGetValue(account, out var entry))
        {
            return ValueTask.FromResult(false);
        }

        lock (entry.Lock)
        {
            return ValueTask.FromResult(
                entry.DrainToken.Length == drainToken.Length &&
                CryptographicOperations.FixedTimeEquals(entry.DrainToken, drainToken.Span));
        }
    }

    public ValueTask EnqueueEnvelopeAsync(RelayDeviceAccountId account, RelayQueuedEnvelopeRecord envelope, CancellationToken ct = default)
    {
        EnqueueRecord(account, envelope, envelope.EnqueuedAtUtc + RelayMailboxDefaults.DefaultEnvelopeTtl);
        return ValueTask.CompletedTask;
    }

    private void EnqueueRecord(RelayDeviceAccountId account, RelayQueuedEnvelopeRecord envelope, DateTimeOffset expiresAtUtc)
    {
        var entry = _mailboxes.GetOrAdd(account, _ => new MailboxEntry());
        lock (entry.Lock)
        {
            entry.Envelopes.Add((envelope, expiresAtUtc));
        }

        _broker?.Publish(account, envelope);
    }

    private bool HasQuotaHeadroom(RelayDeviceAccountId account, long additionalBytes, long maxMailboxBytes)
    {
        if (!_mailboxes.TryGetValue(account, out var entry))
        {
            return additionalBytes <= maxMailboxBytes;
        }

        lock (entry.Lock)
        {
            var existing = entry.Envelopes.Sum(e => (long)e.Record.EnvelopePayload.Length);
            return existing + additionalBytes <= maxMailboxBytes;
        }
    }

    public async ValueTask<DomainResult> EnqueueEnvelopeAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        MailboxEnvelope envelope,
        long maxMailboxBytes,
        CancellationToken ct = default)
    {
        if (!await VerifyDeliveryTokenAsync(account, deliveryToken, ct).ConfigureAwait(false))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_DELIVERY_TOKEN", "Invalid delivery token."));
        }

        var record = new RelayQueuedEnvelopeRecord(
            MailboxQueueId.Parse(Guid.NewGuid().ToString("N")),
            envelope.Ciphertext.ToArray(),
            envelope.EnqueuedAtUtc);
        if (!HasQuotaHeadroom(account, record.EnvelopePayload.Length, maxMailboxBytes))
        {
            return DomainResult.Failure(new DomainError("MAILBOX_QUOTA_EXCEEDED", "Envelope size exceeds relay mailbox quota."));
        }

        EnqueueRecord(account, record, envelope.ExpiresAtUtc);
        return DomainResult.Success();
    }

    public async ValueTask<DomainResult<MismatchedDeviceSet?>> EnqueueAuthenticatedInitialAsync(
        RelayDeviceAccountId account,
        RegistrationId expectedRegistrationId,
        MailboxEnvelope envelope,
        uint envelopeType,
        long maxMailboxBytes,
        CancellationToken ct = default)
    {
        if (!_mailboxes.TryGetValue(account, out var entry))
        {
            return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError("MAILBOX_NOT_FOUND", "Recipient mailbox not found."));
        }

        if (entry.RegistrationId != expectedRegistrationId.Value)
        {
            return DomainResult<MismatchedDeviceSet?>.Success(new MismatchedDeviceSet(
                account.OwnerIdentityId, Array.Empty<DeviceId>(), Array.Empty<DeviceId>(), new[] { account.DeviceId }));
        }

        var record = new RelayQueuedEnvelopeRecord(
            MailboxQueueId.Parse(Guid.NewGuid().ToString("N")),
            envelope.Ciphertext.ToArray(),
            envelope.EnqueuedAtUtc,
            envelopeType);
        if (!HasQuotaHeadroom(account, record.EnvelopePayload.Length, maxMailboxBytes))
        {
            return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                "MAILBOX_QUOTA_EXCEEDED", "Envelope size exceeds relay mailbox quota."));
        }

        EnqueueRecord(account, record, envelope.ExpiresAtUtc);
        return DomainResult<MismatchedDeviceSet?>.Success(null);
    }

    public ValueTask<DomainResult> RegisterDeviceAsync(
        RelayDeviceAccountId account,
        RegistrationId registrationId,
        DeliveryToken accountUak,
        DrainToken drainToken,
        DrainToken? existingDrainToken = null,
        IdentityKey? identityKey = null,
        CancellationToken ct = default)
    {
        var result = RegisterVerifiedInternal(account, accountUak, drainToken, existingDrainToken, identityKey);
        if (result.IsSuccess && _mailboxes.TryGetValue(account, out var entry))
        {
            lock (entry.Lock)
            {
                entry.RegistrationId = registrationId.Value;
            }
        }
        return ValueTask.FromResult(result);
    }

    public ValueTask<DomainResult> LinkDeviceAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId newDeviceId,
        RegistrationId newRegistrationId,
        DrainToken newDrainToken,
        int maxDevicesPerAccount,
        CancellationToken ct = default)
    {
        var ownerEntries = _mailboxes.Where(kv => kv.Key.OwnerIdentityId == ownerIdentityId).ToList();
        var primary = ownerEntries.FirstOrDefault(kv => kv.Key.DeviceId == DeviceId.Primary).Value
            ?? ownerEntries.FirstOrDefault().Value;
        if (primary == null || primary.DeliveryToken.Length == 0)
        {
            return ValueTask.FromResult(DomainResult.Failure(new DomainError("ACCOUNT_NOT_REGISTERED", "Account is not registered.")));
        }

        var existing = ownerEntries.FirstOrDefault(kv => kv.Key.DeviceId == newDeviceId).Value;
        if (existing == null && ownerEntries.Count >= maxDevicesPerAccount)
        {
            return ValueTask.FromResult(DomainResult.Failure(new DomainError(
                "DEVICE_LIMIT_REACHED", "Account has reached the maximum number of linked devices.")));
        }

        byte[] uak;
        byte[] identityKey;
        lock (primary.Lock)
        {
            uak = primary.DeliveryToken.ToArray();
            identityKey = primary.IdentityKey.ToArray();
        }

        var entry = _mailboxes.GetOrAdd(new RelayDeviceAccountId(ownerIdentityId, newDeviceId), _ => new MailboxEntry());
        lock (entry.Lock)
        {
            entry.RegistrationId = newRegistrationId.Value;
            entry.DeliveryToken = uak;
            if (!entry.AuthorizedDeliveryTokens.Any(t => CryptographicOperations.FixedTimeEquals(t, uak)))
            {
                entry.AuthorizedDeliveryTokens.Add(uak);
            }
            entry.DrainToken = newDrainToken.ToArray();
            if (entry.IdentityKey.Length == 0 && identityKey.Length > 0)
            {
                entry.IdentityKey = identityKey;
            }
        }

        return ValueTask.FromResult(DomainResult.Success());
    }

    public ValueTask<DomainResult> UnlinkDeviceAsync(RelayDeviceAccountId account, CancellationToken ct = default)
    {
        _mailboxes.TryRemove(account, out _);
        return ValueTask.FromResult(DomainResult.Success());
    }

    public ValueTask<IReadOnlyList<(DeviceId DeviceId, RegistrationId RegistrationId)>> ListDevicesAsync(
        PublicIdentityId ownerIdentityId, CancellationToken ct = default)
    {
        IReadOnlyList<(DeviceId, RegistrationId)> list = _mailboxes
            .Where(kv => kv.Key.OwnerIdentityId == ownerIdentityId)
            .OrderBy(kv => kv.Key.DeviceId.Value)
            .Select(kv => (kv.Key.DeviceId, new RegistrationId(kv.Value.RegistrationId)))
            .ToArray();
        return ValueTask.FromResult(list);
    }

    public ValueTask DeleteAccountAsync(PublicIdentityId ownerIdentityId, CancellationToken ct = default)
    {
        foreach (var key in _mailboxes.Keys.Where(k => k.OwnerIdentityId == ownerIdentityId).ToArray())
        {
            _mailboxes.TryRemove(key, out _);
        }
        return ValueTask.CompletedTask;
    }

    public async ValueTask<DomainResult<MismatchedDeviceSet?>> EnqueueMultiDeviceAsync(
        PublicIdentityId targetIdentityId,
        DeliveryToken? presentedUak,
        bool authorizedByGroupToken,
        IReadOnlyDictionary<DeviceId, (RegistrationId RegistrationId, MailboxEnvelope Envelope)> deviceEnvelopes,
        uint envelopeType,
        long maxMailboxBytes,
        bool ephemeral,
        CancellationToken ct = default)
    {
        var registered = _mailboxes.Where(kv => kv.Key.OwnerIdentityId == targetIdentityId).ToList();
        if (registered.Count == 0)
        {
            return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError("MAILBOX_NOT_FOUND", "Recipient mailbox not found."));
        }

        if (!authorizedByGroupToken)
        {
            if (presentedUak == null || !await VerifyDeliveryTokenAsync(registered[0].Key, presentedUak, ct).ConfigureAwait(false))
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError("DELIVERY_TOKEN_INVALID", "Invalid delivery token."));
            }
        }

        var missing = registered.Where(r => !deviceEnvelopes.ContainsKey(r.Key.DeviceId)).Select(r => r.Key.DeviceId).ToArray();
        var extra = deviceEnvelopes.Keys.Where(d => registered.All(r => r.Key.DeviceId != d)).ToArray();
        var stale = registered.Where(r => deviceEnvelopes.TryGetValue(r.Key.DeviceId, out var pair) && pair.RegistrationId.Value != r.Value.RegistrationId).Select(r => r.Key.DeviceId).ToArray();
        if (missing.Length > 0 || extra.Length > 0 || stale.Length > 0)
        {
            return DomainResult<MismatchedDeviceSet?>.Success(new MismatchedDeviceSet(targetIdentityId, missing, extra, stale));
        }

        if (!ephemeral)
        {
            foreach (var (deviceId, (_, env)) in deviceEnvelopes)
            {
                var account = new RelayDeviceAccountId(targetIdentityId, deviceId);
                if (!HasQuotaHeadroom(account, env.Ciphertext.Length, maxMailboxBytes))
                {
                    return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                        "MAILBOX_QUOTA_EXCEEDED", "Envelope size exceeds relay mailbox quota."));
                }
            }
        }

        foreach (var (deviceId, (_, env)) in deviceEnvelopes)
        {
            var account = new RelayDeviceAccountId(targetIdentityId, deviceId);
            var record = new RelayQueuedEnvelopeRecord(MailboxQueueId.Parse(env.Id.Value.ToString("N")), env.Ciphertext.ToArray(), env.EnqueuedAtUtc, envelopeType);
            if (!ephemeral)
            {
                EnqueueRecord(account, record, env.ExpiresAtUtc);
            }
            else if (_mailboxes.ContainsKey(account))
            {
                _broker?.Publish(account, record);
            }
        }

        return DomainResult<MismatchedDeviceSet?>.Success(null);
    }

    public async ValueTask<DomainResult<MultiRecipientEnqueueOutcome>> EnqueueMultiRecipientAsync(
        IReadOnlyList<MultiRecipientMailboxItem> recipients,
        long maxMailboxBytes,
        bool ephemeral,
        CancellationToken ct = default)
    {
        var mismatches = new List<MismatchedDeviceSet>();
        var unregistered = new List<PublicIdentityId>();
        foreach (var item in recipients)
        {
            var registered = _mailboxes.Where(kv => kv.Key.OwnerIdentityId == item.RecipientId).ToList();
            if (registered.Count == 0)
            {
                unregistered.Add(item.RecipientId);
                continue;
            }

            var missing = registered.Where(r => !item.ExpectedDevices.ContainsKey(r.Key.DeviceId)).Select(r => r.Key.DeviceId).ToArray();
            var extra = item.ExpectedDevices.Keys.Where(d => registered.All(r => r.Key.DeviceId != d)).ToArray();
            var stale = registered.Where(r => item.ExpectedDevices.TryGetValue(r.Key.DeviceId, out var reg) && reg.Value != r.Value.RegistrationId).Select(r => r.Key.DeviceId).ToArray();
            if (missing.Length > 0 || extra.Length > 0 || stale.Length > 0)
            {
                mismatches.Add(new MismatchedDeviceSet(item.RecipientId, missing, extra, stale));
            }
        }

        if (mismatches.Count > 0)
        {
            return DomainResult<MultiRecipientEnqueueOutcome>.Success(new MultiRecipientEnqueueOutcome(mismatches, unregistered));
        }

        if (!ephemeral)
        {
            foreach (var item in recipients.Where(i => !unregistered.Contains(i.RecipientId)))
            {
                foreach (var deviceId in item.ExpectedDevices.Keys)
                {
                    var account = new RelayDeviceAccountId(item.RecipientId, deviceId);
                    if (!HasQuotaHeadroom(account, item.ReceivedMessageBytes.Length, maxMailboxBytes))
                    {
                        return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError(
                            "MAILBOX_QUOTA_EXCEEDED", "Envelope size exceeds relay mailbox quota."));
                    }
                }
            }
        }

        foreach (var item in recipients.Where(i => !unregistered.Contains(i.RecipientId)))
        {
            foreach (var deviceId in item.ExpectedDevices.Keys)
            {
                var account = new RelayDeviceAccountId(item.RecipientId, deviceId);
                var record = new RelayQueuedEnvelopeRecord(MailboxQueueId.Parse(Guid.NewGuid().ToString("N")), item.ReceivedMessageBytes.ToArray(), item.EnqueuedAtUtc, 1u);
                if (!ephemeral)
                {
                    EnqueueRecord(account, record, item.ExpiresAtUtc);
                }
            }
        }

        return DomainResult<MultiRecipientEnqueueOutcome>.Success(new MultiRecipientEnqueueOutcome(Array.Empty<MismatchedDeviceSet>(), unregistered));
    }

    public ValueTask<IReadOnlyList<RelayQueuedEnvelopeRecord>> GetEnvelopesAsync(RelayDeviceAccountId account, CancellationToken ct = default)
    {
        if (!_mailboxes.TryGetValue(account, out var entry))
        {
            return ValueTask.FromResult<IReadOnlyList<RelayQueuedEnvelopeRecord>>(Array.Empty<RelayQueuedEnvelopeRecord>());
        }

        lock (entry.Lock)
        {
            return ValueTask.FromResult<IReadOnlyList<RelayQueuedEnvelopeRecord>>(entry.Envelopes.Select(e => e.Record).ToArray());
        }
    }

    public ValueTask<int> PurgeMailboxAsync(RelayDeviceAccountId account, CancellationToken ct = default)
    {
        if (!_mailboxes.TryGetValue(account, out var entry))
        {
            return ValueTask.FromResult(0);
        }

        lock (entry.Lock)
        {
            int count = entry.Envelopes.Count;
            entry.Envelopes.Clear();
            return ValueTask.FromResult(count);
        }
    }

    public ValueTask<int> PruneExpiredEnvelopesAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
    {
        var total = 0;
        foreach (var entry in _mailboxes.Values)
        {
            lock (entry.Lock)
            {
                total += entry.Envelopes.RemoveAll(e => e.ExpiresAtUtc <= cutoffUtc);
            }
        }

        return ValueTask.FromResult(total);
    }

    public ValueTask<bool> AcknowledgeEnvelopeAsync(RelayDeviceAccountId account, MailboxQueueId queueId, CancellationToken ct = default)
    {
        if (!_mailboxes.TryGetValue(account, out var entry))
        {
            return ValueTask.FromResult(false);
        }

        lock (entry.Lock)
        {
            int idx = entry.Envelopes.FindIndex(e => e.Record.QueueId == queueId);
            if (idx < 0)
            {
                return ValueTask.FromResult(false);
            }

            entry.Envelopes.RemoveAt(idx);
            return ValueTask.FromResult(true);
        }
    }
}
