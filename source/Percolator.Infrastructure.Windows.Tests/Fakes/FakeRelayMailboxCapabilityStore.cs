namespace Percolator.Infrastructure.Windows.Tests.Fakes;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Minimal in-memory <see cref="IRelayMailboxCapabilityStore"/> test double keyed by
/// <see cref="RelayDeviceAccountId"/>.
/// </summary>
public sealed class FakeRelayMailboxCapabilityStore : IRelayMailboxCapabilityStore
{
    private sealed class MailboxEntry
    {
        public byte[] DeliveryToken { get; set; } = Array.Empty<byte>();
        public List<byte[]> AuthorizedDeliveryTokens { get; } = new();
        public byte[] DrainToken { get; set; } = Array.Empty<byte>();
        public List<RelayQueuedEnvelopeRecord> Envelopes { get; } = new();
        public List<ChannelWriter<RelayQueuedEnvelopeRecord>> Subscribers { get; } = new();
        public object Lock { get; } = new();
    }

    private readonly ConcurrentDictionary<RelayDeviceAccountId, MailboxEntry> _mailboxes = new();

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
        DrainToken? existingDrainToken)
    {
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
                    return DomainResult.Failure(new DomainError(
                        "MAILBOX_OWNERSHIP_MISMATCH", "Cannot overwrite existing mailbox without valid drain token."));
                }
            }

            entry.DeliveryToken = deliveryToken.ToArray();
            entry.AuthorizedDeliveryTokens.Add(deliveryToken.ToArray());
            if (entry.AuthorizedDeliveryTokens.Count > 10)
            {
                entry.AuthorizedDeliveryTokens.RemoveAt(0);
            }
            entry.DrainToken = drainToken.ToArray();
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

    public ValueTask<DrainToken?> GetDrainTokenAsync(RelayDeviceAccountId account, CancellationToken ct = default)
    {
        if (_mailboxes.TryGetValue(account, out var entry))
        {
            lock (entry.Lock)
            {
                if (entry.DrainToken.Length > 0)
                {
                    return ValueTask.FromResult<DrainToken?>(DrainToken.FromSpan(entry.DrainToken));
                }
            }
        }

        return ValueTask.FromResult<DrainToken?>(null);
    }

    public ValueTask EnqueueEnvelopeAsync(RelayDeviceAccountId account, RelayQueuedEnvelopeRecord envelope, CancellationToken ct = default)
    {
        var entry = _mailboxes.GetOrAdd(account, _ => new MailboxEntry());
        List<ChannelWriter<RelayQueuedEnvelopeRecord>> subscribers;
        lock (entry.Lock)
        {
            entry.Envelopes.Add(envelope);
            subscribers = new List<ChannelWriter<RelayQueuedEnvelopeRecord>>(entry.Subscribers);
        }

        foreach (var sub in subscribers)
        {
            sub.TryWrite(envelope);
        }

        return ValueTask.CompletedTask;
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
        await EnqueueEnvelopeAsync(account, record, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> EnqueueAuthenticatedInitialAsync(
        RelayDeviceAccountId account,
        MailboxEnvelope envelope,
        long maxMailboxBytes,
        CancellationToken ct = default)
    {
        var record = new RelayQueuedEnvelopeRecord(
            MailboxQueueId.Parse(Guid.NewGuid().ToString("N")),
            envelope.Ciphertext.ToArray(),
            envelope.EnqueuedAtUtc);
        await EnqueueEnvelopeAsync(account, record, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public ValueTask<IReadOnlyList<RelayQueuedEnvelopeRecord>> GetEnvelopesAsync(RelayDeviceAccountId account, CancellationToken ct = default)
    {
        if (!_mailboxes.TryGetValue(account, out var entry))
        {
            return ValueTask.FromResult<IReadOnlyList<RelayQueuedEnvelopeRecord>>(Array.Empty<RelayQueuedEnvelopeRecord>());
        }

        lock (entry.Lock)
        {
            return ValueTask.FromResult<IReadOnlyList<RelayQueuedEnvelopeRecord>>(entry.Envelopes.ToArray());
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

    public IDisposable SubscribeMailbox(RelayDeviceAccountId account, ChannelWriter<RelayQueuedEnvelopeRecord> writer)
    {
        var entry = _mailboxes.GetOrAdd(account, _ => new MailboxEntry());
        lock (entry.Lock)
        {
            entry.Subscribers.Add(writer);
        }

        return new Subscription(entry, writer);
    }

    public ValueTask<bool> AcknowledgeEnvelopeAsync(RelayDeviceAccountId account, MailboxQueueId queueId, CancellationToken ct = default)
    {
        if (!_mailboxes.TryGetValue(account, out var entry))
        {
            return ValueTask.FromResult(false);
        }

        lock (entry.Lock)
        {
            int idx = entry.Envelopes.FindIndex(e => e.QueueId == queueId);
            if (idx < 0)
            {
                return ValueTask.FromResult(false);
            }

            entry.Envelopes.RemoveAt(idx);
            return ValueTask.FromResult(true);
        }
    }

    private sealed class Subscription : IDisposable
    {
        private readonly MailboxEntry _entry;
        private readonly ChannelWriter<RelayQueuedEnvelopeRecord> _writer;

        public Subscription(MailboxEntry entry, ChannelWriter<RelayQueuedEnvelopeRecord> writer)
        {
            _entry = entry;
            _writer = writer;
        }

        public void Dispose()
        {
            lock (_entry.Lock)
            {
                _entry.Subscribers.Remove(_writer);
            }
        }
    }
}
