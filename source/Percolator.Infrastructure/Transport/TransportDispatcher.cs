namespace Percolator.Infrastructure.Transport;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Application.Services;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Signal.Interop;

public interface ITransportClientInvoker
{
    Task<EnqueueMailboxResponseProto> EnqueueMailboxUnauthenticatedAsync(
        Uri endpoint,
        EnqueueMailboxRequestProto request,
        CancellationToken ct);

    Task<EnqueueMailboxResponseProto> SendInitialHandshakeAuthenticatedAsync(
        PublicIdentityId callerOwnerId,
        Uri endpoint,
        SendInitialHandshakeRequestProto request,
        CancellationToken ct);

    Task<SendMultiRecipientMessageResponseProto> SendMultiRecipientMessageAsync(
        Uri endpoint,
        SendMultiRecipientMessageRequestProto request,
        CancellationToken ct);
}

public sealed class GrpcTransportClientInvoker : ITransportClientInvoker
{
    private readonly IPeerGrpcChannelFactory _channelFactory;

    public GrpcTransportClientInvoker(IPeerGrpcChannelFactory channelFactory)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
    }

    public async Task<EnqueueMailboxResponseProto> EnqueueMailboxUnauthenticatedAsync(
        Uri endpoint,
        EnqueueMailboxRequestProto request,
        CancellationToken ct)
    {
        var channel = _channelFactory.GetOrCreateChannel(endpoint, ChannelPoolKind.Unauthenticated);
        var client = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(channel);
        return await client.EnqueueMailboxAsync(request, cancellationToken: ct);
    }

    public async Task<EnqueueMailboxResponseProto> SendInitialHandshakeAuthenticatedAsync(
        PublicIdentityId callerOwnerId,
        Uri endpoint,
        SendInitialHandshakeRequestProto request,
        CancellationToken ct)
    {
        var channel = _channelFactory.GetOrCreateChannel(endpoint, ChannelPoolKind.Authenticated);
        var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
        return await client.SendInitialHandshakeAsync(request, cancellationToken: ct);
    }

    public async Task<SendMultiRecipientMessageResponseProto> SendMultiRecipientMessageAsync(
        Uri endpoint,
        SendMultiRecipientMessageRequestProto request,
        CancellationToken ct)
    {
        var channel = _channelFactory.GetOrCreateChannel(endpoint, ChannelPoolKind.Unauthenticated);
        var client = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(channel);
        return await client.SendMultiRecipientMessageAsync(request, cancellationToken: ct);
    }
}

public sealed class TransportDispatcher : ITransportDispatcher
{
    private const uint EnvelopeTypeUnidentifiedSender = 1;
    private const byte SignalMessageTypeWhisper = 2;
    private const byte SignalMessageTypePreKey = 3;
    private const byte SignalMessageTypeSenderKey = 7;

    private readonly ITransportClientInvoker _invoker;
    private readonly NativeSealedSenderAdapter _sealedSender;
    private readonly DeliveryCertificateProvider _deliveryCertificateProvider;
    private readonly GroupSendEndorsementCoordinator _endorsementCoordinator;
    private readonly IPeerDeviceRegistrationStore _deviceRegistrationStore;
    private readonly IPeerIdentityKeyPinStore _identityKeyPinStore;
    private readonly IChannelRelayResolver _channelRelayResolver;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IPeerContactRepository _contactRepository;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly IChannelRepository _channelRepository;
    private readonly ISenderKeyDistributionRepository _senderKeyDistributionRepository;
    private readonly IDateTimeProvider _timeProvider;

    public TransportDispatcher(
        ITransportClientInvoker invoker,
        NativeSealedSenderAdapter sealedSender,
        DeliveryCertificateProvider deliveryCertificateProvider,
        GroupSendEndorsementCoordinator endorsementCoordinator,
        IPeerDeviceRegistrationStore deviceRegistrationStore,
        IPeerIdentityKeyPinStore identityKeyPinStore,
        IChannelRelayResolver channelRelayResolver,
        IRelayDirectory relayDirectory,
        IPeerContactRepository contactRepository,
        ILocalIdentityKeyStore identityKeyStore,
        IChannelRepository channelRepository,
        ISenderKeyDistributionRepository senderKeyDistributionRepository,
        IDateTimeProvider timeProvider)
    {
        _invoker = invoker ?? throw new ArgumentNullException(nameof(invoker));
        _sealedSender = sealedSender ?? throw new ArgumentNullException(nameof(sealedSender));
        _deliveryCertificateProvider = deliveryCertificateProvider ?? throw new ArgumentNullException(nameof(deliveryCertificateProvider));
        _endorsementCoordinator = endorsementCoordinator ?? throw new ArgumentNullException(nameof(endorsementCoordinator));
        _deviceRegistrationStore = deviceRegistrationStore ?? throw new ArgumentNullException(nameof(deviceRegistrationStore));
        _identityKeyPinStore = identityKeyPinStore ?? throw new ArgumentNullException(nameof(identityKeyPinStore));
        _channelRelayResolver = channelRelayResolver ?? throw new ArgumentNullException(nameof(channelRelayResolver));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _contactRepository = contactRepository ?? throw new ArgumentNullException(nameof(contactRepository));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _channelRepository = channelRepository ?? throw new ArgumentNullException(nameof(channelRepository));
        _senderKeyDistributionRepository = senderKeyDistributionRepository ?? throw new ArgumentNullException(nameof(senderKeyDistributionRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async ValueTask<DomainResult> SendAsync(OutboxJob job, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        var route = job.Route;
        try
        {
            switch (route.Type)
            {
                case DeliveryRouteType.RelayedOneToOne:
                {
                    var batchResult = await SendMultiDeviceAsync(new[] { job }, ct).ConfigureAwait(false);
                    if (batchResult.IsFailure)
                    {
                        return DomainResult.Failure(batchResult.Error!);
                    }

                    if (batchResult.Value != null)
                    {
                        return DomainResult.Failure(new DomainError(
                            "MISMATCHED_DEVICES",
                            "Relay rejected single-job 1:1 enqueue due to mismatched recipient device set."));
                    }

                    return DomainResult.Success();
                }

                case DeliveryRouteType.RelayedGroup:
                {
                    var groupResult = await SendGroupAsync(job, ct).ConfigureAwait(false);
                    if (groupResult.IsFailure)
                    {
                        return DomainResult.Failure(groupResult.Error!);
                    }

                    if (groupResult.Value!.MismatchedRecipients.Count > 0)
                    {
                        return DomainResult.Failure(new DomainError(
                            "MISMATCHED_DEVICES",
                            "Relay rejected MRM group enqueue due to mismatched recipient device sets."));
                    }

                    return DomainResult.Success();
                }

                default:
                    return DomainResult.Failure(new DomainError("UNSUPPORTED_ROUTE", $"Unsupported route type: {route.Type}"));
            }
        }
        catch (RpcException rpcEx)
        {
            return DomainResult.Failure(new DomainError("RPC_ERROR", rpcEx.Status.Detail ?? rpcEx.Message));
        }
        catch (Exception ex)
        {
            return DomainResult.Failure(new DomainError("TRANSPORT_ERROR", ex.Message));
        }
    }

    public async ValueTask<DomainResult<MismatchedDeviceSet?>> SendMultiDeviceAsync(
        IReadOnlyList<OutboxJob> deviceJobs,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(deviceJobs);
        if (deviceJobs.Count == 0)
        {
            return DomainResult<MismatchedDeviceSet?>.Success(null);
        }

        var first = deviceJobs[0];
        var route = first.Route;
        var targetIdentityId = route.TargetIdentityId ?? first.RecipientIdentityId;
        if (!targetIdentityId.HasValue || !targetIdentityId.Value.IsValid)
        {
            return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                "MISSING_RECIPIENT_ID", "1:1 outbox job is missing a valid TargetIdentityId."));
        }

        try
        {
            var drainToken = await ResolveCallerDrainTokenAsync(
                first.OwnerIdentityId,
                first.SenderDeviceId,
                route.RelayEndpoint,
                ct).ConfigureAwait(false);
            if (drainToken.IsFailure)
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(drainToken.Error!);
            }

            using var callerDrain = drainToken.Value!;
            var senderCertResult = await _deliveryCertificateProvider.GetOrRefreshAsync(
                route.RelayEndpoint,
                new RelayDeviceAccountId(first.OwnerIdentityId, first.SenderDeviceId),
                callerDrain,
                ct).ConfigureAwait(false);
            if (senderCertResult.IsFailure)
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(senderCertResult.Error!);
            }

            var recipientKey = await ResolveRecipientIdentityKeyAsync(
                first.OwnerIdentityId,
                targetIdentityId.Value,
                ct).ConfigureAwait(false);
            if (recipientKey == null)
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "MISSING_RECIPIENT_IDENTITY_KEY",
                    "Recipient identity key is required to construct native Sealed Sender v1 envelopes."));
            }

            using var senderPriv = await _identityKeyStore.GetIdentityPrivateKeyAsync(first.OwnerIdentityId, ct).ConfigureAwait(false);
            if (senderPriv == null)
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "MISSING_SENDER_IDENTITY_KEY",
                    "Local identity private key is required to construct native Sealed Sender v1 envelopes."));
            }

            var registrations = await _deviceRegistrationStore.GetDeviceMapAsync(
                first.OwnerIdentityId,
                targetIdentityId.Value,
                route.RelayIdentityId,
                ct).ConfigureAwait(false);

            // When no 1:1 UAK is present, check if this is a group-scoped pairwise send (e.g. SKDM
            // to a non-contact group co-member) and authorize anonymously via single-member GroupSendFullToken.
            GroupSendFullTokenBytes? singleMemberGroupToken = null;
            if (route.TargetDeliveryToken == null)
            {
                var groupChannel = await _channelRepository.GetGroupByIdAsync(first.ChannelId, ct).ConfigureAwait(false);
                if (groupChannel != null &&
                    groupChannel.ActiveMembers.Any(m => m.Id == first.OwnerIdentityId) &&
                    groupChannel.ActiveMembers.Any(m => m.Id == targetIdentityId.Value))
                {
                    var gseResult = await _endorsementCoordinator.BuildSingleMemberTokenAsync(
                        first.ChannelId,
                        first.OwnerIdentityId,
                        targetIdentityId.Value,
                        ct).ConfigureAwait(false);
                    if (gseResult.IsSuccess && gseResult.Value != null)
                    {
                        singleMemberGroupToken = gseResult.Value;
                    }
                }
            }

            // Expand per-device wire entries: account-level PairwisePlaintext jobs carry their
            // encrypted per-device wire bytes in CachedDevicePayloads; legacy/handshake jobs carry
            // a single pre-encrypted payload per job.
            var deviceEntries = new List<(OutboxJob SourceJob, DeviceId DeviceId, RegistrationId RegistrationId, ReadOnlyMemory<byte> WireBytes)>();
            foreach (var job in deviceJobs)
            {
                if (job.PayloadKind == OutboxPayloadKind.PairwisePlaintext && job.CachedDevicePayloads.Count > 0)
                {
                    foreach (var (devId, (cachedRegId, wireBytes)) in job.CachedDevicePayloads)
                    {
                        var regId = cachedRegId.IsValid
                            ? cachedRegId
                            : registrations.TryGetValue(devId, out var storedReg) ? storedReg : default;
                        deviceEntries.Add((job, devId, regId, wireBytes));
                    }
                }
                else
                {
                    if (!job.RecipientDeviceId.HasValue || !job.RecipientDeviceId.Value.IsValid)
                    {
                        return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                            "MISSING_RECIPIENT_DEVICE_ID",
                            "Pre-encrypted 1:1 outbox job is missing a valid RecipientDeviceId."));
                    }

                    var targetDeviceId = job.RecipientDeviceId.Value;
                    registrations.TryGetValue(targetDeviceId, out var regId);
                    deviceEntries.Add((job, targetDeviceId, regId, job.Payload));
                }
            }

            // Initial handshake path (no account-wide UAK and no group endorsement): send via authenticated RPC.
            if (route.TargetDeliveryToken == null && singleMemberGroupToken == null)
            {
                foreach (var (job, targetDeviceId, regId, wireBytes) in deviceEntries)
                {
                    var directChannelId = ChannelId.DeterministicForDirect(job.OwnerIdentityId, targetIdentityId.Value, route.RelayIdentityId);
                    var groupIdBytes = job.ChannelId != directChannelId ? job.ChannelId.ToByteArray() : null;
                    var sealedBytes = SealOneToOne(
                        senderPriv.Span,
                        recipientKey.Span,
                        senderCertResult.Value!.Span,
                        wireBytes.Span,
                        isPreKey: IsHandshakePackage(wireBytes.Span),
                        groupId: groupIdBytes);

                    var initialRequest = new SendInitialHandshakeRequestProto
                    {
                        OwnerIdentityId = ByteString.CopyFrom(job.OwnerIdentityId.ToByteArray()),
                        DeviceId = job.SenderDeviceId.Value,
                        DrainToken = ByteString.CopyFrom(callerDrain.Span),
                        RecipientIdentityId = ByteString.CopyFrom(targetIdentityId.Value.ToByteArray()),
                        RecipientDeviceId = targetDeviceId.Value,
                        RecipientRegistrationId = regId.IsValid ? regId.Value : 1u,
                        EnvelopePayload = ByteString.CopyFrom(sealedBytes),
                        ExpiresAtUtc = Timestamp.FromDateTimeOffset(_timeProvider.UtcNow.AddDays(7))
                    };

                    var initResponse = await _invoker.SendInitialHandshakeAuthenticatedAsync(
                        job.OwnerIdentityId,
                        route.RelayEndpoint.ToUri(),
                        initialRequest,
                        ct).ConfigureAwait(false);

                    if (initResponse.MismatchedDevices != null &&
                        (initResponse.MismatchedDevices.MissingDevices.Count > 0 ||
                         initResponse.MismatchedDevices.ExtraDevices.Count > 0 ||
                         initResponse.MismatchedDevices.StaleDevices.Count > 0))
                    {
                        var initMismatch = new MismatchedDeviceSet(
                            targetIdentityId.Value,
                            initResponse.MismatchedDevices.MissingDevices.Select(id => new DeviceId((byte)id)).ToArray(),
                            initResponse.MismatchedDevices.ExtraDevices.Select(id => new DeviceId((byte)id)).ToArray(),
                            initResponse.MismatchedDevices.StaleDevices.Select(id => new DeviceId((byte)id)).ToArray());
                        return DomainResult<MismatchedDeviceSet?>.Success(initMismatch);
                    }

                    if (!initResponse.Success)
                    {
                        return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                            "INITIAL_HANDSHAKE_REJECTED",
                            string.IsNullOrWhiteSpace(initResponse.ErrorMessage)
                                ? "Relay rejected initial handshake message."
                                : initResponse.ErrorMessage));
                    }
                }

                return DomainResult<MismatchedDeviceSet?>.Success(null);
            }

            // Standard unauthenticated multi-device EnqueueMailbox path (atomic across all recipient devices).
            var enqueueRequest = new EnqueueMailboxRequestProto
            {
                TargetIdentityId = ByteString.CopyFrom(targetIdentityId.Value.ToByteArray()),
                Ephemeral = false,
                Urgent = true,
                EnvelopeType = EnvelopeTypeUnidentifiedSender
            };
            if (route.TargetDeliveryToken != null)
            {
                enqueueRequest.DeliveryToken = ByteString.CopyFrom(route.TargetDeliveryToken.Span);
            }
            else
            {
                enqueueRequest.GroupSendToken = ByteString.CopyFrom(singleMemberGroupToken!.Span);
            }

            foreach (var (job, targetDeviceId, regId, wireBytes) in deviceEntries)
            {
                var directChannelId = ChannelId.DeterministicForDirect(job.OwnerIdentityId, targetIdentityId.Value, route.RelayIdentityId);
                var groupIdBytes = job.ChannelId != directChannelId ? job.ChannelId.ToByteArray() : null;
                var sealedBytes = SealOneToOne(
                    senderPriv.Span,
                    recipientKey.Span,
                    senderCertResult.Value!.Span,
                    wireBytes.Span,
                    isPreKey: IsHandshakePackage(wireBytes.Span),
                    groupId: groupIdBytes);

                enqueueRequest.DeviceEnvelopes[targetDeviceId.Value] = new DeviceEnvelopeProto
                {
                    RegistrationId = regId.IsValid ? regId.Value : 1u,
                    Payload = ByteString.CopyFrom(sealedBytes)
                };
            }

            var response = await _invoker.EnqueueMailboxUnauthenticatedAsync(
                route.RelayEndpoint.ToUri(),
                enqueueRequest,
                ct).ConfigureAwait(false);

            if (response.MismatchedDevices != null &&
                (response.MismatchedDevices.MissingDevices.Count > 0 ||
                 response.MismatchedDevices.ExtraDevices.Count > 0 ||
                 response.MismatchedDevices.StaleDevices.Count > 0))
            {
                var mismatch = new MismatchedDeviceSet(
                    targetIdentityId.Value,
                    response.MismatchedDevices.MissingDevices.Select(id => new DeviceId((byte)id)).ToArray(),
                    response.MismatchedDevices.ExtraDevices.Select(id => new DeviceId((byte)id)).ToArray(),
                    response.MismatchedDevices.StaleDevices.Select(id => new DeviceId((byte)id)).ToArray());
                return DomainResult<MismatchedDeviceSet?>.Success(mismatch);
            }

            if (!response.Success)
            {
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "RELAY_ENQUEUE_REJECTED",
                    string.IsNullOrWhiteSpace(response.ErrorMessage)
                        ? "Relay rejected mailbox enqueue."
                        : response.ErrorMessage));
            }

            return DomainResult<MismatchedDeviceSet?>.Success(null);
        }
        catch (RpcException rpcEx)
        {
            return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError("RPC_ERROR", rpcEx.Status.Detail ?? rpcEx.Message));
        }
        catch (Exception ex)
        {
            return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError("TRANSPORT_ERROR", ex.Message));
        }
    }

    public async ValueTask<DomainResult<MultiRecipientEnqueueOutcome>> SendGroupAsync(OutboxJob job, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        var route = job.Route;
        try
        {
            Uri? relayUri = route.RelayEndpoint != null
                ? route.RelayEndpoint.ToUri()
                : await _channelRelayResolver.ResolveRelayForChannelAsync(job.ChannelId, ct).ConfigureAwait(false);
            if (relayUri == null)
            {
                return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError("MISSING_RELAY_ENDPOINT", "Relay endpoint is required for RelayedGroup route."));
            }

            var relayEndpoint = RelayEndpoint.FromUri(relayUri);
            var groupChannel = await _channelRepository.GetGroupByIdAsync(job.ChannelId, ct).ConfigureAwait(false);
            if (groupChannel == null)
            {
                return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError("GROUP_NOT_FOUND", "Group channel was not found at drain time."));
            }

            // Encrypt-time vs drain-time roster TOCTOU: this ciphertext was sealed for
            // the sender-key chain distributed at encrypt time. A member promoted (or a
            // device registered) after that point was never sent this chain's SKDM, so
            // sealing to them delivers a permanently undecryptable message. Restrict the
            // fanout to the recorded distribution set for the message's own chain.
            if (!TryReadMessageChainId(job, out var chainId))
            {
                return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError(
                    "GROUP_PAYLOAD_CHAIN_UNREADABLE", "Failed to read the sender-key chain id from the group payload."));
            }

            var distributed = await _senderKeyDistributionRepository.GetDistributedRecipientsAsync(
                job.ChannelId, chainId, ct).ConfigureAwait(false);
            var distributedPairs = new HashSet<(PublicIdentityId, DeviceId)>(
                distributed.Select(d => (d.RecipientIdentityId, d.RecipientDeviceId)));
            var distributedMembers = new HashSet<PublicIdentityId>(distributedPairs.Select(p => p.Item1));

            var drainToken = await ResolveCallerDrainTokenAsync(
                job.OwnerIdentityId,
                job.SenderDeviceId,
                relayEndpoint,
                ct).ConfigureAwait(false);
            if (drainToken.IsFailure)
            {
                return DomainResult<MultiRecipientEnqueueOutcome>.Failure(drainToken.Error!);
            }

            using var callerDrain = drainToken.Value!;
            var senderCertResult = await _deliveryCertificateProvider.GetOrRefreshAsync(
                relayEndpoint,
                new RelayDeviceAccountId(job.OwnerIdentityId, job.SenderDeviceId),
                callerDrain,
                ct).ConfigureAwait(false);
            if (senderCertResult.IsFailure)
            {
                return DomainResult<MultiRecipientEnqueueOutcome>.Failure(senderCertResult.Error!);
            }

            using var senderPriv = await _identityKeyStore.GetIdentityPrivateKeyAsync(job.OwnerIdentityId, ct).ConfigureAwait(false);
            if (senderPriv == null)
            {
                return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError(
                    "MISSING_SENDER_IDENTITY_KEY", "Local identity private key is required for MRM sealing."));
            }

            var mrmTargets = new List<SignalCrypto.SealedSenderRecipientTarget>();
            var endorsedDevices = new List<RelayDeviceAccountId>();
            foreach (var member in groupChannel.ActiveMembers)
            {
                if (member.Id == job.OwnerIdentityId)
                {
                    continue;
                }

                if (!distributedMembers.Contains(member.Id))
                {
                    continue;
                }

                var recipientKey = await ResolveRecipientIdentityKeyAsync(
                    job.OwnerIdentityId,
                    member.Id,
                    ct).ConfigureAwait(false);
                if (recipientKey == null)
                {
                    return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError(
                        "RECIPIENT_IDENTITY_KEY_MISSING",
                        $"Active group member {member.Id} has no known identity key for MRM sealing."));
                }

                var peerRegs = await _deviceRegistrationStore.GetDeviceMapAsync(job.OwnerIdentityId, member.Id, job.Route.RelayIdentityId, ct).ConfigureAwait(false);
                if (peerRegs.Count == 0)
                {
                    return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError(
                        "RECIPIENT_DEVICES_MISSING",
                        $"Active group member {member.Id} has no known device registrations for MRM sealing."));
                }

                var aci16 = member.Id.ToByteArray();
                var pubKey32 = recipientKey.Span.ToArray();
                foreach (var (deviceId, registrationId) in peerRegs)
                {
                    if (!distributedPairs.Contains((member.Id, deviceId)))
                    {
                        continue;
                    }

                    mrmTargets.Add(new SignalCrypto.SealedSenderRecipientTarget(
                        aci16,
                        checked((byte)deviceId.Value),
                        checked((ushort)registrationId.Value),
                        pubKey32));
                    endorsedDevices.Add(new RelayDeviceAccountId(member.Id, deviceId));
                }
            }

            if (mrmTargets.Count == 0)
            {
                return DomainResult<MultiRecipientEnqueueOutcome>.Success(
                    new MultiRecipientEnqueueOutcome(Array.Empty<MismatchedDeviceSet>(), Array.Empty<PublicIdentityId>()));
            }

            var tokenResult = await _endorsementCoordinator.BuildCombinedTokenAsync(
                job.ChannelId,
                job.OwnerIdentityId,
                endorsedDevices,
                ct).ConfigureAwait(false);
            if (tokenResult.IsFailure)
            {
                return DomainResult<MultiRecipientEnqueueOutcome>.Failure(tokenResult.Error!);
            }

            var mrmPayload = _sealedSender.MultiRecipientEncrypt(
                senderPriv.Span,
                mrmTargets,
                senderCertResult.Value!.Span,
                SignalMessageTypeSenderKey,
                (uint)DecryptionErrorContentHint.Implicit,
                job.Payload.Span,
                optionalGroupId: job.ChannelId.ToByteArray());

            var mrmRequest = new SendMultiRecipientMessageRequestProto
            {
                MrmPayload = ByteString.CopyFrom(mrmPayload),
                Ephemeral = false,
                Urgent = true,
                GroupSendToken = ByteString.CopyFrom(tokenResult.Value!.Span)
            };

            var response = await _invoker.SendMultiRecipientMessageAsync(relayUri, mrmRequest, ct).ConfigureAwait(false);
            var unregistered = response.UnregisteredRecipientIds
                .Where(b => b.Length == 16)
                .Select(b => PublicIdentityId.FromBytes(b.Span))
                .ToArray();

            if (response.MismatchedRecipients.Count > 0)
            {
                var mismatches = new List<MismatchedDeviceSet>(response.MismatchedRecipients.Count);
                foreach (var entry in response.MismatchedRecipients)
                {
                    if (entry.TargetIdentityId.Length != 16 || entry.MismatchedDevices == null) continue;
                    mismatches.Add(new MismatchedDeviceSet(
                        PublicIdentityId.FromBytes(entry.TargetIdentityId.Span),
                        entry.MismatchedDevices.MissingDevices.Select(id => new DeviceId((byte)id)).ToArray(),
                        entry.MismatchedDevices.ExtraDevices.Select(id => new DeviceId((byte)id)).ToArray(),
                        entry.MismatchedDevices.StaleDevices.Select(id => new DeviceId((byte)id)).ToArray()));
                }

                return DomainResult<MultiRecipientEnqueueOutcome>.Success(new MultiRecipientEnqueueOutcome(mismatches, unregistered));
            }

            if (!response.Success)
            {
                return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError(
                    "GROUP_DISPATCH_REJECTED",
                    string.IsNullOrWhiteSpace(response.ErrorMessage)
                        ? "Relay rejected multi-recipient group message."
                        : response.ErrorMessage));
            }

            return DomainResult<MultiRecipientEnqueueOutcome>.Success(
                new MultiRecipientEnqueueOutcome(Array.Empty<MismatchedDeviceSet>(), unregistered));
        }
        catch (RpcException rpcEx)
        {
            return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError("RPC_ERROR", rpcEx.Status.Detail ?? rpcEx.Message));
        }
        catch (Exception ex)
        {
            return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError("TRANSPORT_ERROR", ex.Message));
        }
    }

    private static bool TryReadMessageChainId(OutboxJob job, out SenderKeyChainId chainId)
    {
        chainId = default;
        try
        {
            var package = GroupSessionPackageProto.Parser.ParseFrom(job.Payload.Span);
            using var message = SignalCrypto.DeserializeSenderKeyMessage(package.Ciphertext.Span);
            var keyId = SignalCrypto.GetKeyId(message);
            if (keyId == 0 || keyId > SenderKeyChainId.MaxValue)
            {
                return false;
            }

            chainId = new SenderKeyChainId(keyId);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task<IdentityKey?> ResolveRecipientIdentityKeyAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        CancellationToken ct)
    {
        var contact = await _contactRepository.GetByPeerIdAsync(ownerId, peerId, ct).ConfigureAwait(false);
        if (contact?.PrimaryPublicKey != null)
        {
            return contact.PrimaryPublicKey;
        }

        return await _identityKeyPinStore.GetPinnedKeyAsync(ownerId, peerId, ct).ConfigureAwait(false);
    }

    private byte[] SealOneToOne(
        ReadOnlySpan<byte> senderPrivateKey32,
        ReadOnlySpan<byte> recipientIdentityKey32,
        ReadOnlySpan<byte> senderCertificateBytes,
        ReadOnlySpan<byte> innerPayload,
        bool isPreKey,
        byte[]? groupId = null)
    {
        return _sealedSender.EncryptV1(
            senderPrivateKey32,
            recipientIdentityKey32,
            senderCertificateBytes,
            isPreKey ? SignalMessageTypePreKey : SignalMessageTypeWhisper,
            (uint)DecryptionErrorContentHint.Resendable,
            innerPayload,
            groupId);
    }

    private static bool IsHandshakePackage(ReadOnlySpan<byte> payload)
    {
        try
        {
            var handshakeProto = HandshakeInvitationPackageProto.Parser.ParseFrom(payload);
            return handshakeProto != null &&
                   handshakeProto.InitiatorIdentityKey.Length == 32 &&
                   handshakeProto.InitiatorEphemeralKey.Length == 32;
        }
        catch (InvalidProtocolBufferException)
        {
            return false;
        }
    }

    private async Task<DomainResult<DrainToken>> ResolveCallerDrainTokenAsync(
        PublicIdentityId ownerId,
        DeviceId senderDeviceId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct)
    {
        var entries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var entry = entries.FirstOrDefault(e => e.Endpoint == relayEndpoint && e.LinkedOwnerIdentityIds.Contains(ownerId));
        if (entry == null)
        {
            return DomainResult<DrainToken>.Failure(new DomainError(
                "RELAY_NOT_LINKED",
                "Local account is not linked to the target relay endpoint."));
        }

        var tokens = await _relayDirectory.GetMailboxTokensAsync(ownerId, senderDeviceId, entry.RelayIdentityId, ct).ConfigureAwait(false);
        if (tokens.IsFailure || tokens.Value == null)
        {
            return DomainResult<DrainToken>.Failure(tokens.IsFailure
                ? tokens.Error
                : new DomainError(
                    "MISSING_DRAIN_TOKEN",
                    "Could not resolve caller drain token for relay."));
        }

        return DomainResult<DrainToken>.Success(tokens.Value.DrainToken);
    }
}
