namespace Percolator.Domain.Delivery.Ports;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Mailbox capability store keyed by account-device (<see cref="RelayDeviceAccountId"/>).
/// Mailboxes, queued envelopes, and delivery authorization are addressed by account ACI +
/// device; delivery is authorized by the account-wide 16-byte UAK and draining by the
/// per-device drain token.
/// </summary>
public interface IRelayMailboxCapabilityStore
{
    ValueTask RegisterAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        DrainToken drainToken,
        CancellationToken ct = default);

    ValueTask<DomainResult> RegisterVerifiedAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        DrainToken drainToken,
        DrainToken? existingDrainToken = null,
        CancellationToken ct = default);

    ValueTask<bool> VerifyDeliveryTokenAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        CancellationToken ct = default);

    ValueTask<bool> VerifyDrainTokenAsync(
        RelayDeviceAccountId account,
        DrainToken drainToken,
        CancellationToken ct = default);

    ValueTask<DrainToken?> GetDrainTokenAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default);

    ValueTask EnqueueEnvelopeAsync(
        RelayDeviceAccountId account,
        RelayQueuedEnvelopeRecord envelope,
        CancellationToken ct = default);

    ValueTask<DomainResult> EnqueueEnvelopeAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        MailboxEnvelope envelope,
        long maxMailboxBytes,
        CancellationToken ct = default);

    ValueTask<DomainResult> EnqueueAuthenticatedInitialAsync(
        RelayDeviceAccountId account,
        MailboxEnvelope envelope,
        long maxMailboxBytes,
        CancellationToken ct = default);

    ValueTask<IReadOnlyList<RelayQueuedEnvelopeRecord>> GetEnvelopesAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default);

    /// <summary>
    /// Destructively removes every queued envelope for the mailbox without
    /// materializing payloads — used when a mailbox binding is deleted.
    /// Returns the number of envelopes removed.
    /// </summary>
    ValueTask<int> PurgeMailboxAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default);

    /// <summary>
    /// Registers a live-envelope subscriber for a connected mailbox stream.
    /// Notification is best-effort: implementations persist before notifying and
    /// push via <c>TryWrite</c>, so a full channel drops only the live copy — the
    /// envelope still arrives on the next connect's initial replay.
    /// </summary>
    IDisposable SubscribeMailbox(
        RelayDeviceAccountId account,
        ChannelWriter<RelayQueuedEnvelopeRecord> writer);

    ValueTask<bool> AcknowledgeEnvelopeAsync(
        RelayDeviceAccountId account,
        MailboxQueueId queueId,
        CancellationToken ct = default);
}
