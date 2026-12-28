using Microsoft.Extensions.Logging;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Services;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Delivery;

/// <summary>
/// Reconciles the sender-side peer device set after the relay rejects an atomic multi-device
/// enqueue with a <see cref="MismatchedDeviceSet"/>:
/// <list type="bullet">
/// <item><b>Missing</b> (relay-registered, unknown to sender): fetch the device's pre-key
/// bundle anonymously, verify both SPK and PQSPK signatures against the contact's pinned
/// primary identity key (relay device-injection guard), record the registration id, and
/// initiate a fresh handshake so future fan-out includes the device.</item>
/// <item><b>Extra</b> (sender-known, not relay-registered): drop the device and any session.</item>
/// <item><b>Stale</b> (registration-id mismatch — device re-registered): delete the worthless
/// session and re-fetch the bundle for the new registration id.</item>
/// </list>
/// Best-effort per device: one device's healing failure never blocks the others, because the
/// retry immediately after healing must not be skipped for healthy devices.
/// </summary>
public sealed class MismatchedDeviceHealer
{
    private readonly IPeerDeviceRegistrationStore _deviceStore;
    private readonly IRatchetSessionRepository _sessionRepo;
    private readonly IPeerContactRepository _contactRepo;
    private readonly IPeerMailboxRoutingRepository _routingRepo;
    private readonly IRelayAnonymousPreKeyClient _preKeyClient;
    private readonly GroupSendEndorsementCoordinator _endorsementCoordinator;
    private readonly IHandshakeInitiator _handshakeInitiator;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IPeerIdentityKeyPinStore _identityKeyPinStore;
    private readonly IChannelLockService _channelLockService;
    private readonly ILogger<MismatchedDeviceHealer> _logger;

    public MismatchedDeviceHealer(
        IPeerDeviceRegistrationStore deviceStore,
        IRatchetSessionRepository sessionRepo,
        IPeerContactRepository contactRepo,
        IPeerMailboxRoutingRepository routingRepo,
        IRelayAnonymousPreKeyClient preKeyClient,
        GroupSendEndorsementCoordinator endorsementCoordinator,
        IHandshakeInitiator handshakeInitiator,
        ICryptoEngine cryptoEngine,
        ILocalDeviceContext localDeviceContext,
        IDateTimeProvider timeProvider,
        IPeerIdentityKeyPinStore identityKeyPinStore,
        IChannelLockService channelLockService,
        ILogger<MismatchedDeviceHealer> logger)
    {
        _deviceStore = deviceStore ?? throw new ArgumentNullException(nameof(deviceStore));
        _sessionRepo = sessionRepo ?? throw new ArgumentNullException(nameof(sessionRepo));
        _contactRepo = contactRepo ?? throw new ArgumentNullException(nameof(contactRepo));
        _routingRepo = routingRepo ?? throw new ArgumentNullException(nameof(routingRepo));
        _preKeyClient = preKeyClient ?? throw new ArgumentNullException(nameof(preKeyClient));
        _endorsementCoordinator = endorsementCoordinator ?? throw new ArgumentNullException(nameof(endorsementCoordinator));
        _handshakeInitiator = handshakeInitiator ?? throw new ArgumentNullException(nameof(handshakeInitiator));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _identityKeyPinStore = identityKeyPinStore ?? throw new ArgumentNullException(nameof(identityKeyPinStore));
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IReadOnlyDictionary<DeviceId, PreKeyBundle>> HealAsync(
        PublicIdentityId ownerId,
        MismatchedDeviceSet mismatch,
        RelayEndpoint endpoint,
        PublicIdentityId relayIdentityId,
        ChannelId? groupChannelId = null,
        bool establishEmptySessionForMissing = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mismatch);
        var senderDeviceId = _localDeviceContext.LocalDeviceId;
        var targetId = mismatch.TargetIdentityId;
        var healedBundles = new Dictionary<DeviceId, PreKeyBundle>();

        var pairwiseLockId = ChannelId.DeterministicForDirect(ownerId, targetId, relayIdentityId);
        foreach (var device in mismatch.ExtraDevices)
        {
            await TryStepAsync($"extra-device removal for {targetId}:{device.Value}", async () =>
            {
                await _deviceStore.RemoveAsync(ownerId, targetId, relayIdentityId, device, ct).ConfigureAwait(false);
                using (await _channelLockService.AcquireLockAsync(pairwiseLockId, ct).ConfigureAwait(false))
                {
                    await _sessionRepo.DeleteRecordAsync(ownerId, senderDeviceId, targetId, device, relayIdentityId, ct).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
        }

        foreach (var device in mismatch.StaleDevices)
        {
            await TryStepAsync($"stale-device session reset for {targetId}:{device.Value}", async () =>
            {
                // Archive rather than delete: the peer may still hold this session active
                // (e.g. responder side never learned our relay RegistrationId, so the first
                // outbound send trips a spurious stale signal) and in-flight messages must
                // remain decryptable — libsignal keeps previous_sessions for exactly this.
                using (await _channelLockService.AcquireLockAsync(pairwiseLockId, ct).ConfigureAwait(false))
                {
                    var record = await _sessionRepo.GetRecordAsync(
                        ownerId, senderDeviceId, targetId, device, relayIdentityId, ct).ConfigureAwait(false);
                    if (record != null)
                    {
                        record.ArchiveCurrentActiveSession();
                        await _sessionRepo.SaveRecordAsync(record, ct).ConfigureAwait(false);
                    }
                }
                var bundle = await FetchAndVerifyBundleAsync(ownerId, targetId, device, endpoint, relayIdentityId, groupChannelId, ct).ConfigureAwait(false);
                if (bundle != null)
                {
                    await _deviceStore.UpsertAsync(ownerId, targetId, relayIdentityId, device, bundle.RegistrationId, ct).ConfigureAwait(false);
                    healedBundles[device] = bundle;
                }
            }).ConfigureAwait(false);
        }

        foreach (var device in mismatch.MissingDevices)
        {
            await TryStepAsync($"missing-device session establishment for {targetId}:{device.Value}", async () =>
            {
                var bundle = await FetchAndVerifyBundleAsync(ownerId, targetId, device, endpoint, relayIdentityId, groupChannelId, ct).ConfigureAwait(false);
                if (bundle == null)
                {
                    return;
                }

                await _deviceStore.UpsertAsync(ownerId, targetId, relayIdentityId, device, bundle.RegistrationId, ct).ConfigureAwait(false);
                healedBundles[device] = bundle;

                if (establishEmptySessionForMissing)
                {
                    var initiate = await _handshakeInitiator.InitiateHandshakeAsync(
                        ownerId,
                        senderDeviceId,
                        targetId,
                        endpoint,
                        relayIdentityId,
                        bundle,
                        groupChannelId: groupChannelId,
                        ct: ct).ConfigureAwait(false);
                    if (initiate.IsFailure)
                    {
                        _logger.LogWarning(
                            "Handshake initiation for missing device {DeviceId} of {TargetId} failed: {ErrorCode}",
                            device.Value, targetId.Value, initiate.Error!.Code);
                    }
                }
            }).ConfigureAwait(false);
        }

        return healedBundles;
    }

    /// <summary>
    /// Fetches the device's bundle anonymously and verifies both pre-key signatures against
    /// the contact's pinned primary identity key. Returns null when the fetch fails, no
    /// pinned key exists, or either signature is invalid — fail closed against relay
    /// device-injection.
    /// </summary>
    private async Task<PreKeyBundle?> FetchAndVerifyBundleAsync(
        PublicIdentityId ownerId,
        PublicIdentityId targetId,
        DeviceId device,
        RelayEndpoint endpoint,
        PublicIdentityId relayIdentityId,
        ChannelId? groupChannelId,
        CancellationToken ct)
    {
        var route = await _routingRepo.GetRouteForExchangeAsync(ownerId, targetId, relayIdentityId, _timeProvider.UtcNow, ct).ConfigureAwait(false);
        var uak = route?.DeliveryToken;
        GroupSendFullTokenBytes? singleMemberGroupToken = null;
        if (uak == null && groupChannelId.HasValue)
        {
            var gse = await _endorsementCoordinator.BuildSingleMemberTokenAsync(groupChannelId.Value, ownerId, targetId, ct).ConfigureAwait(false);
            if (gse.IsSuccess)
            {
                singleMemberGroupToken = gse.Value;
            }
        }

        var fetch = await _preKeyClient.FetchPreKeyBundleAnonymousAsync(
            endpoint, targetId, device, uak, singleMemberGroupToken, ct).ConfigureAwait(false);
        if (fetch.IsFailure)
        {
            _logger.LogWarning(
                "Anonymous pre-key fetch for {TargetId} device {DeviceId} failed: {ErrorCode}",
                targetId.Value, device.Value, fetch.Error!.Code);
            return null;
        }

        var bundle = fetch.Value!;
        if (bundle.DeviceId != device)
        {
            _logger.LogWarning(
                "Relay returned bundle for wrong device ({Returned} != {Requested}) for {TargetId}; rejecting",
                bundle.DeviceId.Value, device.Value, targetId.Value);
            return null;
        }

        var contact = await _contactRepo.GetByPeerIdAsync(ownerId, targetId, ct).ConfigureAwait(false);
        var pinnedKey = contact?.PrimaryPublicKey
            ?? await _identityKeyPinStore.GetPinnedKeyAsync(ownerId, targetId, ct).ConfigureAwait(false);
        if (pinnedKey == null)
        {
            _logger.LogWarning(
                "No pinned identity key for {TargetId}; cannot verify device {DeviceId} bundle — failing closed",
                targetId.Value, device.Value);
            return null;
        }

        if (!bundle.IdentityKey.Equals(pinnedKey))
        {
            _logger.LogWarning(
                "Bundle identity key mismatch for {TargetId} device {DeviceId} — possible relay device-injection; rejecting",
                targetId.Value, device.Value);
            return null;
        }

        var spkValid = _cryptoEngine.VerifyEd25519Signature(
            pinnedKey, bundle.SignedPreKey.Span, bundle.SignedPreKeySignature.Span);
        var pqspkValid = _cryptoEngine.VerifyEd25519Signature(
            pinnedKey, bundle.PqPreKeyPublic.Span, bundle.PqPreKeySignature.Span);
        if (!spkValid || !pqspkValid)
        {
            _logger.LogWarning(
                "Pre-key signature verification failed for {TargetId} device {DeviceId} (SPK: {SpkValid}, PQSPK: {PqValid}) — rejecting injected bundle",
                targetId.Value, device.Value, spkValid, pqspkValid);
            return null;
        }

        var keyPinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
            ownerId, targetId, bundle.IdentityKey, _timeProvider.UtcNow, IdentityTrustDirection.Sending, ct).ConfigureAwait(false);
        if (keyPinOutcome == IdentityPinOutcome.KeyMismatch)
        {
            _logger.LogWarning(
                "Bundle identity key mismatched pinned key during pin for {TargetId} device {DeviceId} — rejecting",
                targetId.Value, device.Value);
            return null;
        }
        return bundle;
    }

    private async Task TryStepAsync(string description, Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Mismatch healing step failed: {Description}", description);
        }
    }
}

