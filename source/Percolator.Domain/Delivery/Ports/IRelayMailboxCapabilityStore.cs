namespace Percolator.Domain.Delivery.Ports;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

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

    ValueTask<DomainResult<MismatchedDeviceSet?>> EnqueueAuthenticatedInitialAsync(
        RelayDeviceAccountId account,
        RegistrationId expectedRegistrationId,
        MailboxEnvelope envelope,
        uint envelopeType,
        long maxMailboxBytes,
        CancellationToken ct = default);

    ValueTask<DomainResult> RegisterDeviceAsync(
        RelayDeviceAccountId account,
        RegistrationId registrationId,
        DeliveryToken accountUak,
        DrainToken drainToken,
        DrainToken? existingDrainToken = null,
        CancellationToken ct = default);

    ValueTask<DomainResult> LinkDeviceAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId newDeviceId,
        RegistrationId newRegistrationId,
        DrainToken newDrainToken,
        CancellationToken ct = default);

    ValueTask<DomainResult> UnlinkDeviceAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default);

    ValueTask<IReadOnlyList<(DeviceId DeviceId, RegistrationId RegistrationId)>> ListDevicesAsync(
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default);

    ValueTask DeleteAccountAsync(
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default);

    ValueTask<DomainResult<MismatchedDeviceSet?>> EnqueueMultiDeviceAsync(
        PublicIdentityId targetIdentityId,
        DeliveryToken? presentedUak,
        bool authorizedByGroupToken,
        IReadOnlyDictionary<DeviceId, (RegistrationId RegistrationId, MailboxEnvelope Envelope)> deviceEnvelopes,
        uint envelopeType,
        long maxMailboxBytes,
        bool ephemeral,
        CancellationToken ct = default);

    ValueTask<DomainResult<MultiRecipientEnqueueOutcome>> EnqueueMultiRecipientAsync(
        IReadOnlyList<MultiRecipientMailboxItem> recipients,
        long maxMailboxBytes,
        bool ephemeral,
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
    /// Destructively removes every queued envelope whose ExpiresAtUtc is at or before
    /// <paramref name="cutoffUtc"/>. Returns the number of rows removed. Periodic
    /// sweep counterpart to <see cref="PurgeMailboxAsync"/> — the TTL is enforced
    /// physically, not only on read.
    /// </summary>
    ValueTask<int> PruneExpiredEnvelopesAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default);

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
