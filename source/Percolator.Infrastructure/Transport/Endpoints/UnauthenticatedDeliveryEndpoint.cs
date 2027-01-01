using Percolator.Infrastructure.Security;

namespace Percolator.Infrastructure.Transport.Endpoints;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport.Relay;
using Percolator.PluginSdk;
using System.Net;

public sealed class UnauthenticatedDeliveryEndpoint : UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceBase
{
    private readonly IRelayProfileRepository _profileRepository;
    private readonly ILocalChunkStore _chunkStore;
    private readonly IRelayMailboxCapabilityStore _capabilityStore;
    private readonly IRelayPreKeyRepository _preKeyRepository;
    private readonly IRelayHostingPolicyProvider _policyProvider;
    private readonly RelayEphemeralTokenStore _ephemeralTokenStore;
    private readonly NativeSealedSenderAdapter _sealedSenderAdapter;
    private readonly IZkGroupVerifier _zkGroupVerifier;
    private readonly IRelayServerSecretParamsProvider _serverSecretParamsProvider;
    private readonly IDateTimeProvider _timeProvider;
    private readonly PublicIdentityId _relayIdentityId;
    private readonly BlobStagingOptions _blobStagingOptions;
    private readonly IPreAuthRateLimiter _preAuthRateLimiter;
    private readonly InMemoryAuthenticatedMemberRateLimiter _inboundBytesLimiter;
    private readonly InMemoryAuthenticatedMemberRateLimiter _anonymousFetchPairLimiter;

    public UnauthenticatedDeliveryEndpoint(
        IRelayProfileRepository profileRepository,
        ILocalChunkStore chunkStore,
        IRelayMailboxCapabilityStore capabilityStore,
        IRelayPreKeyRepository preKeyRepository,
        IRelayHostingPolicyProvider policyProvider,
        RelayEphemeralTokenStore ephemeralTokenStore,
        NativeSealedSenderAdapter sealedSenderAdapter,
        IZkGroupVerifier zkGroupVerifier,
        IRelayServerSecretParamsProvider serverSecretParamsProvider,
        IDateTimeProvider timeProvider,
        PublicIdentityId relayIdentityId,
        BlobStagingOptions blobStagingOptions,
        IPreAuthRateLimiter preAuthRateLimiter,
        RelayEndpointRateLimiters rateLimiters)
    {
        _profileRepository = profileRepository ?? throw new ArgumentNullException(nameof(profileRepository));
        _chunkStore = chunkStore ?? throw new ArgumentNullException(nameof(chunkStore));
        _capabilityStore = capabilityStore ?? throw new ArgumentNullException(nameof(capabilityStore));
        _preKeyRepository = preKeyRepository ?? throw new ArgumentNullException(nameof(preKeyRepository));
        _policyProvider = policyProvider ?? throw new ArgumentNullException(nameof(policyProvider));
        _ephemeralTokenStore = ephemeralTokenStore ?? throw new ArgumentNullException(nameof(ephemeralTokenStore));
        _sealedSenderAdapter = sealedSenderAdapter ?? throw new ArgumentNullException(nameof(sealedSenderAdapter));
        _zkGroupVerifier = zkGroupVerifier ?? throw new ArgumentNullException(nameof(zkGroupVerifier));
        _serverSecretParamsProvider = serverSecretParamsProvider ?? throw new ArgumentNullException(nameof(serverSecretParamsProvider));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _relayIdentityId = relayIdentityId.IsValid
            ? relayIdentityId
            : throw new ArgumentException("Relay identity must be a valid PublicIdentityId — the hosting exchange must set it before endpoints are constructed.", nameof(relayIdentityId));
        _blobStagingOptions = blobStagingOptions ?? throw new ArgumentNullException(nameof(blobStagingOptions));
        _preAuthRateLimiter = preAuthRateLimiter ?? throw new ArgumentNullException(nameof(preAuthRateLimiter));
        ArgumentNullException.ThrowIfNull(rateLimiters);
        _inboundBytesLimiter = rateLimiters.InboundEnvelopeBytes;
        _anonymousFetchPairLimiter = rateLimiters.AnonymousPreKeyFetchPair;
    }

    public override async Task<EnqueueMailboxResponseProto> EnqueueMailbox(EnqueueMailboxRequestProto request, ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (request.AuthCase == EnqueueMailboxRequestProto.AuthOneofCase.None ||
            (request.AuthCase == EnqueueMailboxRequestProto.AuthOneofCase.DeliveryToken && request.DeliveryToken.IsEmpty) ||
            (request.AuthCase == EnqueueMailboxRequestProto.AuthOneofCase.GroupSendToken && request.GroupSendToken.IsEmpty))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Either delivery_token or group_send_token is required for unauthenticated mailbox delivery."));
        }

        if (request.TargetIdentityId.Length != 16)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Target identity id (16B) is required."));
        }

        if (request.DeviceEnvelopes.Count == 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "At least one device envelope is required."));
        }

        uint envelopeType = request.EnvelopeType == 0u ? 1u : request.EnvelopeType;
        if (envelopeType != 1u)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Anonymous delivery requires envelope_type 1 (UNIDENTIFIED_SENDER); PLAINTEXT_CONTENT is not accepted."));
        }

        var remoteIp = ResolveRemoteIp(context);
        if (_preAuthRateLimiter.IsAuthThrottled(remoteIp))
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Too many authentication failures from this source."));
        }

        var targetIdentityId = PublicIdentityId.FromBytes(request.TargetIdentityId.Span);
        DeliveryToken? deliveryToken = null;
        bool authorizedByGroupToken = false;

        switch (request.AuthCase)
        {
            case EnqueueMailboxRequestProto.AuthOneofCase.DeliveryToken:
                if (request.DeliveryToken.Length != 16)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Delivery token UAK must be 16 bytes."));
                }
                deliveryToken = DeliveryToken.FromSpan(request.DeliveryToken.Span);
                break;

            case EnqueueMailboxRequestProto.AuthOneofCase.GroupSendToken:
                if (request.GroupSendToken.IsEmpty)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Group send token is required."));
                }

                var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);
                bool gseValid = _zkGroupVerifier.VerifyGroupSendFullToken(
                    GroupSendFullTokenBytes.FromSpan(request.GroupSendToken.Span),
                    [targetIdentityId],
                    _timeProvider.UtcNow,
                    serverSecretParams);
                if (!gseValid)
                {
                    _preAuthRateLimiter.RecordAuthFailure(remoteIp);
                    throw new RpcException(new Status(StatusCode.PermissionDenied, "GROUP_SEND_TOKEN_INVALID"));
                }

                authorizedByGroupToken = true;
                break;

            default:
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Either delivery_token or group_send_token is required for unauthenticated mailbox delivery."));
        }

        // Verify the presented UAK before charging the destination byte bucket —
        // an unauthenticated caller with a bogus token must not be able to drain
        // a victim's inbound budget. The UAK ring is account-wide and pinned on
        // every device row, so the primary row is authoritative.
        if (deliveryToken != null)
        {
            var primaryAccount = new RelayDeviceAccountId(targetIdentityId, DeviceId.Primary);
            bool uakValid = await _capabilityStore.VerifyDeliveryTokenAsync(
                primaryAccount, deliveryToken, context.CancellationToken);
            if (!uakValid)
            {
                _preAuthRateLimiter.RecordAuthFailure(remoteIp);
                throw new RpcException(new Status(StatusCode.PermissionDenied, "DELIVERY_TOKEN_INVALID"));
            }
        }

        var now = _timeProvider.UtcNow;
        var expiresAt = now.Add(policy.EnvelopeTtl);

        var deviceEnvelopes = new Dictionary<DeviceId, (RegistrationId RegistrationId, MailboxEnvelope Envelope)>(request.DeviceEnvelopes.Count);
        foreach (var kv in request.DeviceEnvelopes)
        {
            if (kv.Key == 0 || kv.Value == null || kv.Value.RegistrationId is 0 or > 16383 || kv.Value.Payload.IsEmpty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Each device envelope requires a non-zero device_id, valid registration_id (1..16383), and non-empty payload."));
            }

            if (kv.Value.Payload.Length > policy.MaxMailboxBytes)
            {
                throw new RpcException(new Status(StatusCode.ResourceExhausted, "Envelope size exceeds relay mailbox quota."));
            }

            var deviceId = new DeviceId(kv.Key);
            var registrationId = new RegistrationId(kv.Value.RegistrationId);
            var recipientAccount = new RelayDeviceAccountId(targetIdentityId, deviceId);
            var envelope = new MailboxEnvelope(
                EnvelopeId.New(),
                recipientAccount,
                kv.Value.Payload.ToByteArray(),
                now,
                expiresAt);

            deviceEnvelopes[deviceId] = (registrationId, envelope);
        }

        // Tier-1 destination-account byte bucket: bounds sealed-sender write floods
        // aimed at one victim regardless of the sender's source address.
        long inboundCost = 0;
        foreach (var kv in deviceEnvelopes)
        {
            inboundCost += kv.Value.Envelope.Ciphertext.Length;
        }

        if (!await _inboundBytesLimiter.TryConsumeAsync(targetIdentityId, "inbound.bytes", cost: inboundCost, ct: context.CancellationToken))
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Inbound envelope byte budget exceeded for this destination."));
        }

        var enqueueResult = await _capabilityStore.EnqueueMultiDeviceAsync(
            targetIdentityId,
            deliveryToken,
            authorizedByGroupToken,
            deviceEnvelopes,
            envelopeType,
            policy.MaxMailboxBytes,
            request.Ephemeral,
            context.CancellationToken).ConfigureAwait(false);

        if (enqueueResult.IsFailure)
        {
            if (enqueueResult.Error!.Code == "PERMISSION_DENIED")
            {
                _preAuthRateLimiter.RecordAuthFailure(remoteIp);
            }

            var statusCode = enqueueResult.Error!.Code is "MAILBOX_QUOTA_EXCEEDED" or "ENVELOPE_TOO_LARGE"
                ? StatusCode.ResourceExhausted
                : StatusCode.PermissionDenied;
            throw new RpcException(new Status(statusCode, enqueueResult.Error.Description));
        }

        var mismatch = enqueueResult.Value;
        if (mismatch != null)
        {
            var mismatchProto = new MismatchedDevicesProto();
            foreach (var d in mismatch.MissingDevices)
            {
                mismatchProto.MissingDevices.Add(d.Value);
            }
            foreach (var d in mismatch.ExtraDevices)
            {
                mismatchProto.ExtraDevices.Add(d.Value);
            }
            foreach (var d in mismatch.StaleDevices)
            {
                mismatchProto.StaleDevices.Add(d.Value);
            }

            return new EnqueueMailboxResponseProto
            {
                Success = false,
                ErrorMessage = "MISMATCHED_DEVICES",
                MismatchedDevices = mismatchProto
            };
        }

        return new EnqueueMailboxResponseProto { Success = true };
    }

    public override async Task<SendMultiRecipientMessageResponseProto> SendMultiRecipientMessage(
        SendMultiRecipientMessageRequestProto request,
        ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (request.MrmPayload.IsEmpty || request.GroupSendToken.IsEmpty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "mrm_payload and group_send_token are required."));
        }

        if (request.MrmPayload.Length > policy.MaxMailboxBytes)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "MRM payload exceeds relay mailbox quota."));
        }

        // Auth-throttle check must precede the native MRM parse — otherwise a
        // throttled source can still burn CPU in ParseAndSliceMrm.
        var remoteIp = ResolveRemoteIp(context);
        if (_preAuthRateLimiter.IsAuthThrottled(remoteIp))
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Too many authentication failures from this source."));
        }

        IReadOnlyList<Signal.Interop.SignalCrypto.SealedSenderMrmRecipient> slicedRecipients;
        try
        {
            slicedRecipients = _sealedSenderAdapter.ParseAndSliceMrm(request.MrmPayload.Span);
        }
        catch (Exception)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Failed to parse MRM payload."));
        }

        if (slicedRecipients.Count == 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "MRM payload contains zero recipients."));
        }

        if (slicedRecipients.Count > policy.MaxMultiRecipientCount)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "MRM recipient count exceeds the relay ceiling."));
        }

        // Deduplicate recipient ACIs before verifying the GroupSendFullToken.
        var uniqueRecipientIds = new List<PublicIdentityId>(slicedRecipients.Count);
        var seenAcis = new HashSet<PublicIdentityId>();
        foreach (var recipient in slicedRecipients)
        {
            if (recipient.RecipientAci16.Length != 16)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "MRM recipient ACI must be 16 bytes."));
            }

            var recipientId = PublicIdentityId.FromBytes(recipient.RecipientAci16);
            if (seenAcis.Add(recipientId))
            {
                uniqueRecipientIds.Add(recipientId);
            }
        }

        var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);
        var fullToken = GroupSendFullTokenBytes.FromSpan(request.GroupSendToken.Span);
        bool tokenValid = _zkGroupVerifier.VerifyGroupSendFullToken(
            fullToken,
            uniqueRecipientIds,
            _timeProvider.UtcNow,
            serverSecretParams);

        if (!tokenValid)
        {
            _preAuthRateLimiter.RecordAuthFailure(remoteIp);
            throw new RpcException(new Status(StatusCode.PermissionDenied, "GROUP_SEND_TOKEN_INVALID"));
        }

        // Tier-1 per-destination byte bucket — charge each victim its own received bytes.
        var inboundCost = new Dictionary<PublicIdentityId, long>();
        foreach (var recipient in slicedRecipients)
        {
            if (recipient.ReceivedMessageBytes == null || recipient.ReceivedMessageBytes.Length == 0)
            {
                continue;
            }

            var rid = PublicIdentityId.FromBytes(recipient.RecipientAci16);
            inboundCost.TryGetValue(rid, out var acc);
            inboundCost[rid] = acc + recipient.ReceivedMessageBytes.Length;
        }

        // Atomic multi-recipient charge: either every destination's bucket is debited or
        // none is — a rejected MRM must never partially drain a victim's inbound quota.
        if (!await _inboundBytesLimiter.TryConsumeBatchAsync(inboundCost, "inbound.bytes", context.CancellationToken))
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Inbound envelope byte budget exceeded for a destination."));
        }

        var now = _timeProvider.UtcNow;
        var expiresAt = now.Add(policy.EnvelopeTtl);
        var seenPairs = new HashSet<(PublicIdentityId, DeviceId)>();
        var items = new List<MultiRecipientMailboxItem>(slicedRecipients.Count);
        foreach (var recipient in slicedRecipients)
        {
            if (recipient.ReceivedMessageBytes == null || recipient.ReceivedMessageBytes.Length == 0)
            {
                continue;
            }

            var recipientId = PublicIdentityId.FromBytes(recipient.RecipientAci16);
            var expectedDevices = new Dictionary<DeviceId, RegistrationId>(recipient.Devices.Count);
            foreach (var (deviceIdByte, registrationIdValue) in recipient.Devices)
            {
                if (deviceIdByte == 0 || registrationIdValue is 0 or > 16383)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "MRM recipient device requires non-zero device_id and registration_id (1..16383)."));
                }

                var deviceId = new DeviceId(deviceIdByte);
                if (!seenPairs.Add((recipientId, deviceId)))
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Multi-recipient message contains duplicate recipient device."));
                }

                expectedDevices[deviceId] = new RegistrationId(registrationIdValue);
            }

            items.Add(new MultiRecipientMailboxItem(
                recipientId,
                expectedDevices,
                recipient.ReceivedMessageBytes,
                now,
                expiresAt));
        }

        var enqueueResult = await _capabilityStore.EnqueueMultiRecipientAsync(
            items,
            policy.MaxMailboxBytes,
            request.Ephemeral,
            context.CancellationToken).ConfigureAwait(false);

        if (enqueueResult.IsFailure)
        {
            var statusCode = enqueueResult.Error!.Code == "MAILBOX_QUOTA_EXCEEDED"
                ? StatusCode.ResourceExhausted
                : StatusCode.InvalidArgument;
            throw new RpcException(new Status(statusCode, enqueueResult.Error.Description));
        }

        var outcome = enqueueResult.Value!;
        var response = new SendMultiRecipientMessageResponseProto
        {
            Success = outcome.MismatchedRecipients.Count == 0
        };
        if (outcome.MismatchedRecipients.Count > 0)
        {
            response.ErrorMessage = "MISMATCHED_DEVICES";
        }

        foreach (var unreg in outcome.UnregisteredRecipientIds)
        {
            response.UnregisteredRecipientIds.Add(ByteString.CopyFrom(unreg.ToByteArray()));
        }

        foreach (var mismatch in outcome.MismatchedRecipients)
        {
            var mismatchProto = new MismatchedDevicesProto();
            foreach (var d in mismatch.MissingDevices) mismatchProto.MissingDevices.Add(d.Value);
            foreach (var d in mismatch.ExtraDevices) mismatchProto.ExtraDevices.Add(d.Value);
            foreach (var d in mismatch.StaleDevices) mismatchProto.StaleDevices.Add(d.Value);

            response.MismatchedRecipients.Add(new RecipientMismatchedDevicesProto
            {
                TargetIdentityId = ByteString.CopyFrom(mismatch.TargetIdentityId.ToByteArray()),
                MismatchedDevices = mismatchProto
            });
        }

        return response;
    }

    public override async Task<FetchPreKeyBundleResponseProto> FetchPreKeyBundleAnonymous(
        FetchPreKeyBundleAnonymousRequestProto request,
        ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (!policy.IsFeatureEnabled(RelayFeatureFlags.PreKeys))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "PreKeys feature is disabled on this relay."));
        }

        if (request.TargetIdentityId.Length != 16)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Target identity id (16B) is required."));
        }

        var remoteIp = ResolveRemoteIp(context);
        if (_preAuthRateLimiter.IsAuthThrottled(remoteIp))
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Too many authentication failures from this source."));
        }

        var targetOwnerId = PublicIdentityId.FromBytes(request.TargetIdentityId.Span);
        RelayDeviceAccountId? targetAccount;

        switch (request.AuthCase)
        {
            case FetchPreKeyBundleAnonymousRequestProto.AuthOneofCase.DeliveryToken:
                if (request.DeliveryToken.Length != 16)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Delivery token UAK must be 16 bytes."));
                }

                // Signal OptionalAccess parity: a missing account, missing device, and a
                // bad UAK are indistinguishable — collapse all three to PermissionDenied
                // so the pre-auth path is not an existence oracle.
                targetAccount = await ResolveFetchTargetAsync(targetOwnerId, request, context);
                bool uakValid = targetAccount.HasValue && await _capabilityStore.VerifyDeliveryTokenAsync(
                    targetAccount.Value,
                    DeliveryToken.FromSpan(request.DeliveryToken.Span),
                    context.CancellationToken);
                if (!uakValid)
                {
                    _preAuthRateLimiter.RecordAuthFailure(remoteIp);
                    throw new RpcException(new Status(StatusCode.PermissionDenied, "UNAUTHORIZED_DELIVERY_TOKEN"));
                }
                break;

            case FetchPreKeyBundleAnonymousRequestProto.AuthOneofCase.GroupSendToken:
                if (request.GroupSendToken.IsEmpty)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Group send token is required."));
                }

                var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);
                bool gseValid = _zkGroupVerifier.VerifyGroupSendFullToken(
                    GroupSendFullTokenBytes.FromSpan(request.GroupSendToken.Span),
                    [targetOwnerId],
                    _timeProvider.UtcNow,
                    serverSecretParams);
                if (!gseValid)
                {
                    _preAuthRateLimiter.RecordAuthFailure(remoteIp);
                    throw new RpcException(new Status(StatusCode.PermissionDenied, "GROUP_SEND_TOKEN_INVALID"));
                }

                targetAccount = await ResolveFetchTargetAsync(targetOwnerId, request, context);
                if (!targetAccount.HasValue)
                {
                    throw new RpcException(new Status(StatusCode.NotFound, "Target pre-key bundle not found."));
                }
                break;

            default:
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Either delivery_token or group_send_token is required."));
        }

        // Destination-scoped dispense limiter keyed on the target only: an unsalted
        // hash of the caller's IP is trivially reversible and would record a
        // (sender IP → target identity) social-graph edge in memory. The caller IP
        // contributes nothing to the key (RH-003 / metadata minimization).
        if (!await _anonymousFetchPairLimiter.TryConsumeAsync(targetOwnerId, "anon.fetch", ct: context.CancellationToken))
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Anonymous pre-key fetch rate exceeded."));
        }

        var account = targetAccount!.Value;
        var hostedBefore = await _preKeyRepository.GetAsync(account, context.CancellationToken);
        var consumed = await _preKeyRepository.ConsumePreKeyBundleAsync(account, context.CancellationToken);
        if (consumed == null || hostedBefore == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Target pre-key bundle not found."));
        }

        var response = new FetchPreKeyBundleResponseProto
        {
            IdentityKey = ByteString.CopyFrom(consumed.IdentityKey.Span),
            SignedPrekey = ByteString.CopyFrom(consumed.SignedPreKey.Span),
            PrekeySignature = ByteString.CopyFrom(consumed.SignedPreKeySignature.Span),
            SignedPrekeyId = consumed.SignedPreKeyId.Value,
            PqPrekeyId = consumed.PqPreKeyId.Value,
            PqPrekey = ByteString.CopyFrom(consumed.PqPreKeyPublic.Span),
            PqPrekeySignature = ByteString.CopyFrom(consumed.PqPreKeySignature.Span),
            SelectedDeviceId = account.DeviceId.Value,
            RegistrationId = hostedBefore.RegistrationId.Value
        };

        if (consumed.OneTimePreKey != null)
        {
            response.OneTimePrekey = ByteString.CopyFrom(consumed.OneTimePreKey.Span);
            response.OneTimePrekeyId = consumed.OneTimePreKeyId;
        }

        return response;
    }

    private static IPAddress? ResolveRemoteIp(ServerCallContext context)
    {
        try
        {
            return context.GetHttpContext()?.Connection.RemoteIpAddress;
        }
        catch
        {
            return null;
        }
    }

    private async Task<RelayDeviceAccountId?> ResolveFetchTargetAsync(
        PublicIdentityId targetOwnerId,
        FetchPreKeyBundleAnonymousRequestProto request,
        ServerCallContext context)
    {
        if (request.HasDeviceId)
        {
            return new RelayDeviceAccountId(targetOwnerId, new DeviceId(request.DeviceId));
        }

        var bundles = await _preKeyRepository.GetAllForAccountAsync(targetOwnerId, context.CancellationToken);
        var selected = bundles.FirstOrDefault(b => b.DeviceId == DeviceId.Primary)
            ?? bundles.OrderBy(b => b.DeviceId.Value).FirstOrDefault();
        return selected?.Account;
    }

    public override async Task<ProfileFetchResponseProto> GetProfile(ProfileFetchRequestProto request, ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (!policy.IsFeatureEnabled(RelayFeatureFlags.Profiles))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Profiles feature is disabled on this relay."));
        }

        if (request.BlindedLocator.Length != 32)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Blinded locator must be exactly 32 bytes."));
        }

        try
        {
            var locator = BlindedProfileLocator.FromSpan(request.BlindedLocator.Span);
            var slot = await _profileRepository.GetSlotAsync(locator, context.CancellationToken);

            if (slot == null)
            {
                return new ProfileFetchResponseProto { Found = false };
            }

            return new ProfileFetchResponseProto
            {
                Found = true,
                Nonce = ByteString.CopyFrom(slot.Package.Nonce),
                Ciphertext = ByteString.CopyFrom(slot.Package.Ciphertext),
                Revision = slot.Revision,
                ExpiresAtUtc = Timestamp.FromDateTimeOffset(slot.ExpiresAtUtc)
            };
        }
        catch (RpcException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new RpcException(new Status(StatusCode.Internal, "GetProfile handler failed."));
        }
    }

    public override async Task<ProfileUploadResponseProto> UploadProfile(ProfileUploadRequestProto request, ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (!policy.IsFeatureEnabled(RelayFeatureFlags.Profiles))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Profiles feature is disabled on this relay."));
        }

        if (request.UploadToken.Length != 32)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Upload token must be exactly 32 bytes."));
        }

        // Validate request shape before consuming the single-use upload token so a
        // malformed call cannot burn a caller's legitimately-issued token.
        if (request.BlindedLocator.Length != 32)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Blinded locator must be exactly 32 bytes."));
        }

        if (request.WriteToken.Length != 32)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Write token must be exactly 32 bytes."));
        }

        if (request.Nonce.Length != 12)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Nonce must be 12 bytes."));
        }

        if (request.Ciphertext.Length != RelayHostedProfileSlot.ExactPackageSizeBytes)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"Ciphertext package must be exactly {RelayHostedProfileSlot.ExactPackageSizeBytes} bytes."));
        }

        try
        {
            var locator = BlindedProfileLocator.FromSpan(request.BlindedLocator.Span);
            var writeToken = ProfileWriteToken.FromSpan(request.WriteToken.Span);
            var package = new ProfileCiphertextPackage(request.Nonce.ToByteArray(), request.Ciphertext.ToByteArray());

            var expiresAtUtc = _timeProvider.UtcNow.AddDays(30);
            var createResult = RelayHostedProfileSlot.Create(locator, writeToken, package, request.Revision, expiresAtUtc);
            if (createResult.IsFailure)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, createResult.Error!.Description));
            }

            // Pre-validate write token and revision before consuming the single-use
            // upload token — a rejected write must not burn the caller's token.
            // SaveSlotAsync still performs the authoritative atomic re-check.
            var existing = await _profileRepository.GetSlotAsync(locator, context.CancellationToken);
            if (existing != null)
            {
                var presentedHash = SHA256.HashData(writeToken.Span);
                if (!CryptographicOperations.FixedTimeEquals(existing.WriteTokenHash, presentedHash))
                {
                    throw new RpcException(new Status(StatusCode.Aborted, "Invalid write token for profile slot."));
                }

                if (request.Revision <= existing.Revision)
                {
                    throw new RpcException(new Status(StatusCode.Aborted, "New profile revision must be strictly greater than current revision."));
                }
            }

            var tokenCheck = _ephemeralTokenStore.TryConsumeUploadFormToken(request.UploadToken.Span, request.Ciphertext.Length);
            if (tokenCheck.IsFailure)
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, "UPLOAD_TOKEN_INVALID"));
            }

            var saveResult = await _profileRepository.SaveSlotAsync(createResult.Value!, context.CancellationToken);
            if (saveResult.IsFailure)
            {
                throw new RpcException(new Status(StatusCode.Aborted, saveResult.Error!.Description));
            }

            return new ProfileUploadResponseProto
            {
                Success = true
            };
        }
        catch (RpcException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new RpcException(new Status(StatusCode.Internal, "UploadProfile handler failed."));
        }
    }

    public override async Task<ProfileDeleteResponseProto> DeleteProfile(ProfileDeleteRequestProto request, ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (!policy.IsFeatureEnabled(RelayFeatureFlags.Profiles))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Profiles feature is disabled on this relay."));
        }

        if (request.BlindedLocator.Length != 32 || request.WriteToken.Length != 32)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Locator and write token must be 32 bytes."));
        }

        var locator = BlindedProfileLocator.FromSpan(request.BlindedLocator.Span);
        var writeToken = ProfileWriteToken.FromSpan(request.WriteToken.Span);

        var result = await _profileRepository.DeleteSlotAsync(locator, writeToken, context.CancellationToken);
        return new ProfileDeleteResponseProto
        {
            Success = result.IsSuccess
        };
    }

    public override async Task DownloadBlindBlob(
        BlindBlobDownloadRequestProto request,
        IServerStreamWriter<BlindBlobChunkProto> responseStream,
        ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (!policy.IsFeatureEnabled(RelayFeatureFlags.Blobs))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Blobs feature is disabled on this relay."));
        }

        if (request.BlobId.Length != 32)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Blob ID must be exactly 32 bytes (SHA-256)."));
        }

        var blobId = BlobId.FromSha256(request.BlobId.ToByteArray());
        bool exists = await _chunkStore.HasBlobAsync(blobId, context.CancellationToken);
        if (!exists)
        {
            throw new RpcException(new Status(StatusCode.NotFound, $"Blob {blobId} not found."));
        }

        // Total-duration deadline: a client trickling reads at ~1 B/s would otherwise pin
        // a server stream and file handle indefinitely; egress bytes are inherently
        // bounded by MaxUploadBlobBytes (blobs cannot exceed it).
        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        deadlineCts.CancelAfter(policy.DownloadIdleTimeout);

        using var stream = await _chunkStore.OpenReadAsync(blobId, deadlineCts.Token);
        byte[] buffer = new byte[64 * 1024];
        uint chunkIndex = 0;
        int bytesRead;

        while ((bytesRead = await stream.ReadAsync(buffer, deadlineCts.Token)) > 0)
        {
            var chunk = new BlindBlobChunkProto
            {
                ChunkIndex = chunkIndex++,
                ChunkData = ByteString.CopyFrom(buffer, 0, bytesRead),
                IsFinalChunk = stream.Position >= stream.Length,
                BlobId = request.BlobId
            };

            await responseStream.WriteAsync(chunk);
        }
    }

    public override async Task<BlindBlobUploadResponseProto> UploadBlindBlob(
        IAsyncStreamReader<BlindBlobChunkProto> requestStream,
        ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (!policy.IsFeatureEnabled(RelayFeatureFlags.Blobs))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Blobs feature is disabled on this relay."));
        }

        // Consume the caller's single-use upload token BEFORE touching disk — an
        // unauthenticated stream must not churn staging-file I/O.
        if (!await requestStream.MoveNext(context.CancellationToken))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "UPLOAD_TOKEN_INVALID"));
        }

        var firstChunk = requestStream.Current;
        if (!firstChunk.HasUploadToken || firstChunk.UploadToken.IsEmpty)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "UPLOAD_TOKEN_INVALID"));
        }

        var tokenResult = _ephemeralTokenStore.TryConsumeUploadFormToken(firstChunk.UploadToken.Span, firstChunk.ChunkData.Length);
        if (tokenResult.IsFailure)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "UPLOAD_TOKEN_INVALID"));
        }

        long authorizedMaxBytes = Math.Min(policy.MaxUploadBlobBytes, tokenResult.Value);

        // Total-duration deadline bounds slow-upload handle retention independent of
        // the byte budget.
        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        deadlineCts.CancelAfter(policy.UploadDeadline);

        // Stage inside the composition's blob root as .percolator-part residue —
        // same filesystem as the chunk store (so commit is a same-device write)
        // and inside the host's designated writable mount; the shared blob-root
        // initializer sweeps orphans left by a mid-upload kill on next boot.
        Directory.CreateDirectory(_blobStagingOptions.StagingDirectory);
        string tempPath = Path.Combine(_blobStagingOptions.StagingDirectory, $"blob_up_{Guid.NewGuid():N}.percolator-part");
        byte[]? blobIdBytes = null;
        long totalBytes = 0;

        try
        {
            using (var tempFile = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.DeleteOnClose))
            {
                using var incrementalHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                var chunk = firstChunk;
                while (true)
                {
                    if (chunk.HasBlobId)
                    {
                        if (chunk.BlobId.Length != 32)
                        {
                            throw new RpcException(new Status(StatusCode.InvalidArgument, "Blob ID must be exactly 32 bytes (SHA-256)."));
                        }

                        if (blobIdBytes == null)
                        {
                            blobIdBytes = chunk.BlobId.ToByteArray();
                        }
                        else if (!CryptographicOperations.FixedTimeEquals(blobIdBytes, chunk.BlobId.Span))
                        {
                            throw new RpcException(new Status(StatusCode.InvalidArgument, "Conflicting Blob ID declared across stream chunks."));
                        }
                    }

                    totalBytes += chunk.ChunkData.Length;
                    if (totalBytes > authorizedMaxBytes)
                    {
                        throw new RpcException(new Status(StatusCode.PermissionDenied, "UPLOAD_TOKEN_INVALID"));
                    }

                    incrementalHash.AppendData(chunk.ChunkData.Span);
                    await tempFile.WriteAsync(chunk.ChunkData.Memory, deadlineCts.Token);
                    if (chunk.IsFinalChunk)
                    {
                        break;
                    }

                    if (!await requestStream.MoveNext(deadlineCts.Token))
                    {
                        break;
                    }
                    chunk = requestStream.Current;
                }

                if (blobIdBytes == null)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Missing or invalid Blob ID in stream chunks."));
                }

                Span<byte> actualHash = stackalloc byte[32];
                if (!incrementalHash.TryGetHashAndReset(actualHash, out int bytesWritten) || bytesWritten != 32)
                {
                    throw new RpcException(new Status(StatusCode.Internal, "Failed to compute SHA-256 hash."));
                }

                if (!CryptographicOperations.FixedTimeEquals(actualHash, blobIdBytes))
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Uploaded blob SHA-256 digest does not match declared BlobId."));
                }

                tempFile.Position = 0;
                var blobId = BlobId.FromSha256(blobIdBytes);
                await _chunkStore.SaveBlobAsync(blobId, tempFile, context.CancellationToken);

                return new BlindBlobUploadResponseProto
                {
                    Success = true,
                    BlobUri = $"/blobs/{blobId}"
                };
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
