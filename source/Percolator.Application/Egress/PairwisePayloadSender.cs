using System.Security.Cryptography;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Security;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Application.Egress;

/// <summary>
/// Relayed 1:1 egress path: padding, per-device direct-ratchet encryption fan-out across
/// every registered device of the recipient account, route resolution, and atomic outbox
/// persistence — one outbox job per (recipient, device). <see cref="OutboundPayloadContext.RecipientDeviceId"/>
/// is ignored for fan-out: the device set comes from the peer device registration store and
/// the contact record.
/// </summary>
public sealed class PairwisePayloadSender : IPairwisePayloadSender
{
    private readonly IRatchetSessionRepository _sessionRepo;
    private readonly ISessionWirePacker _sessionWirePacker;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IOutboxRepository _outboxRepo;
    private readonly IPeerMailboxRoutingRepository _routingRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IChannelLockService _channelLockService;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IPeerDeviceRegistrationStore _deviceRegistrationStore;
    private readonly IPeerContactRepository _contactRepo;

    public PairwisePayloadSender(
        IRatchetSessionRepository sessionRepo,
        ISessionWirePacker sessionWirePacker,
        ICryptoEngine cryptoEngine,
        IOutboxRepository outboxRepo,
        IPeerMailboxRoutingRepository routingRepo,
        IChannelRepository channelRepo,
        IDateTimeProvider timeProvider,
        IChannelLockService channelLockService,
        IEventPublisher eventPublisher,
        ILocalDeviceContext localDeviceContext,
        IPeerDeviceRegistrationStore deviceRegistrationStore,
        IPeerContactRepository contactRepo)
    {
        _sessionRepo = sessionRepo ?? throw new ArgumentNullException(nameof(sessionRepo));
        _sessionWirePacker = sessionWirePacker ?? throw new ArgumentNullException(nameof(sessionWirePacker));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _outboxRepo = outboxRepo ?? throw new ArgumentNullException(nameof(outboxRepo));
        _routingRepo = routingRepo ?? throw new ArgumentNullException(nameof(routingRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _deviceRegistrationStore = deviceRegistrationStore ?? throw new ArgumentNullException(nameof(deviceRegistrationStore));
        _contactRepo = contactRepo ?? throw new ArgumentNullException(nameof(contactRepo));
    }

    public async ValueTask<DomainResult> SendPairwisePayloadAsync(OutboundPayloadContext context, CancellationToken ct = default)
    {
        if (!context.RecipientIdentityId.HasValue)
        {
            return DomainResult.Failure(new DomainError(
                "RECIPIENT_REQUIRED", "Pairwise payload sender requires a recipient identity."));
        }

        var targetId = context.RecipientIdentityId.Value;
        var senderDeviceId = _localDeviceContext.LocalDeviceId;

        // Resolve the recipient device set: registration-store entries (relay-reconciled)
        // unioned with contact-recorded devices, falling back to the context device when
        // nothing is known yet (pre-contact group co-members).
        var devices = await ResolveRecipientDevicesAsync(context, targetId, ct).ConfigureAwait(false);
        if (devices.Count == 0)
        {
            return DomainResult.Failure(new DomainError(
                "NO_RECIPIENT_DEVICES", $"No known devices for recipient {targetId}."));
        }

        // Phase 1: Payload Pack with Bucketed Padding (SYS-PAYLOAD-LENGTH-PADDING)
        byte[] innerPlaintext = new byte[1 + context.Payload.Length];
        innerPlaintext[0] = context.AppId.Value;
        context.Payload.Span.CopyTo(innerPlaintext.AsSpan(1));

        byte[] padded = PayloadPadding.ApplyPadding(innerPlaintext);

        var perDeviceWireBytes = new Dictionary<DeviceId, ReadOnlyMemory<byte>>();
        try
        {
            // Phase 2: Crypto Ratchet Step per device (Scoped Lock)
            var pairwiseLockId = ChannelId.DeterministicForDirect(
                context.SenderIdentityId,
                targetId);
            using (await _channelLockService.AcquireLockAsync(pairwiseLockId, ct).ConfigureAwait(false))
            {
                foreach (var device in devices)
                {
                    var session = await _sessionRepo.GetSessionAsync(
                        context.SenderIdentityId, senderDeviceId, targetId, device, ct).ConfigureAwait(false);
                    if (session == null)
                    {
                        // No session for this device yet — healing/session establishment is
                        // responsible for it; skip rather than failing the whole fan-out.
                        continue;
                    }

                    var stepResult = session.StepSendingChain(_cryptoEngine);
                    if (!stepResult.IsSuccess)
                    {
                        return DomainResult.Failure(stepResult.Error!);
                    }

                    var (msgCounter, msgKey, localEphemeralKey) = stepResult.Value;
                    var header = new RatchetHeader(
                        localEphemeralKey ?? session.LocalEphemeralPublicKey!,
                        msgCounter,
                        session.PreviousSendingChainLength);

                    byte[] ciphertext;
                    using (msgKey)
                    using (var expanded = msgKey.Expand(msgCounter))
                    {
                        ciphertext = _cryptoEngine.EncryptAesGcm(
                            expanded.CipherKey,
                            expanded.Nonce,
                            padded,
                            header.EphemeralPublicKey.Span);
                    }

                    await _sessionRepo.SaveSessionAsync(session, ct).ConfigureAwait(false);

                    perDeviceWireBytes[device] = _sessionWirePacker.PackDirectRatchetMessage(header, ciphertext);
                }
            }
        }
        finally
        {
            // Deterministic Zeroization (SYS-DETERMINISTIC-ZEROIZATION)
            CryptographicOperations.ZeroMemory(innerPlaintext);
            CryptographicOperations.ZeroMemory(padded);
        }

        if (perDeviceWireBytes.Count == 0)
        {
            return DomainResult.Failure(new DomainError(
                "SESSION_NOT_FOUND", "No active ratchet session exists for any recipient device."));
        }

        // Phase 3: Route Resolve — direct channel endpoint first, group endpoint fallback
        // (group-scoped pairwise control traffic rides the group relay).
        var directChannel = await _channelRepo.GetDirectByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
        RelayEndpoint? relayEndpoint = directChannel?.RelayEndpoint;
        if (relayEndpoint == null)
        {
            var groupChannel = await _channelRepo.GetGroupByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
            relayEndpoint = groupChannel?.RelayEndpoint;
        }

        if (relayEndpoint == null)
        {
            return DomainResult.Failure(new DomainError(
                "MISSING_RELAY_ENDPOINT", "Channel has no associated RelayEndpoint."));
        }

        var cap = await _routingRepo.GetRouteForExchangeAsync(
            targetId,
            relayEndpoint,
            _timeProvider.UtcNow,
            ct).ConfigureAwait(false);

        Delivery.DeliveryRoute route;
        if (cap != null)
        {
            route = new Delivery.DeliveryRoute(
                DeliveryRouteType.RelayedOneToOne,
                targetId,
                cap.RelayEndpoint,
                cap.DeliveryToken);
        }
        else
        {
            var groupChannel = await _channelRepo.GetGroupByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
            if (groupChannel == null ||
                !groupChannel.ActiveMembers.Any(m => m.Id == context.SenderIdentityId) ||
                !groupChannel.ActiveMembers.Any(m => m.Id == targetId))
            {
                return DomainResult.Failure(new DomainError(
                    "NO_RELAY_ROUTE_AVAILABLE", $"No active relay route available for peer {targetId} on {relayEndpoint.Value}."));
            }

            route = Delivery.DeliveryRoute.RelayedOneToOne(targetId, relayEndpoint, targetDeliveryToken: null);
        }

        // Phase 4: Atomic Outbox Persistence Guarantee — one job per recipient device.
        foreach (var (device, wireBytes) in perDeviceWireBytes)
        {
            var jobResult = OutboxJob.Create(
                context.ChannelId,
                context.SenderIdentityId,
                senderDeviceId,
                targetId,
                device,
                route,
                wireBytes,
                _timeProvider);

            if (!jobResult.IsSuccess)
            {
                return DomainResult.Failure(jobResult.Error!);
            }

            var job = jobResult.Value!;
            await _outboxRepo.SaveAsync(job, ct).ConfigureAwait(false);

            if (job.Status == OutboxStatus.Pending)
            {
                await _eventPublisher.PublishAsync(
                    new OutboxJobEnqueuedEvent(job.Id, job.OwnerIdentityId, _timeProvider.UtcNow), ct).ConfigureAwait(false);
            }
        }

        return DomainResult.Success();
    }

    private async Task<IReadOnlyList<DeviceId>> ResolveRecipientDevicesAsync(
        OutboundPayloadContext context,
        Domain.Identities.PublicIdentityId targetId,
        CancellationToken ct)
    {
        var stored = await _deviceRegistrationStore.GetDeviceMapAsync(targetId, ct).ConfigureAwait(false);
        if (stored.Count > 0)
        {
            return stored.Keys.OrderBy(d => d.Value).ToArray();
        }

        var devices = new HashSet<DeviceId>();
        var contact = await _contactRepo.GetByPeerIdAsync(context.SenderIdentityId, targetId, ct).ConfigureAwait(false);
        if (contact != null)
        {
            foreach (var deviceId in contact.RegisteredDevices)
            {
                devices.Add(deviceId);
            }
        }

        if (devices.Count == 0 && context.RecipientDeviceId.IsValid)
        {
            devices.Add(context.RecipientDeviceId);
        }

        return devices.OrderBy(d => d.Value).ToArray();
    }
}
