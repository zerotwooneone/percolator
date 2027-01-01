namespace Percolator.Infrastructure.Transport.Endpoints;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport.Relay;

public sealed class AuthenticatedRelayEndpoint : AuthenticatedRelayService.AuthenticatedRelayServiceBase
{
    private static readonly byte[] RegisterMailboxPopPrefix = Encoding.UTF8.GetBytes("Percolator.RegisterMailbox");
    private static readonly byte[] RelayIdentityPopPrefix = Encoding.UTF8.GetBytes("Percolator.RelayIdentityPop.v1");
    private static readonly byte[] DeleteAccountPopPrefix = Encoding.UTF8.GetBytes("Percolator.DeleteAccount");
    private static readonly TimeSpan DeleteAccountClockSkew = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SenderCertificateTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan MailboxStreamAuthTimeout = TimeSpan.FromSeconds(30);

    private readonly IRelayMailboxCapabilityStore _capabilityStore;
    private readonly IMailboxNotificationBroker _notificationBroker;
    private readonly IRelayPreKeyRepository _preKeyRepository;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IRelayHostingPolicyProvider _policyProvider;
    private readonly ILocalRelayAssociationRepository _localAssociationRepo;
    private readonly IPendingMailboxRegistrationRepository _pendingRegistrationRepo;
    private readonly IAuthenticatedMemberRateLimiter _rateLimiter;
    private readonly RelayEphemeralTokenStore _ephemeralTokenStore;
    private readonly NativeSealedSenderAdapter _sealedSenderAdapter;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IRelaySigningKeyProvider _signingKeyProvider;
    private readonly IRelayServerSecretParamsProvider? _serverSecretParamsProvider;
    private readonly ZkgroupCryptographyService? _zkgroupCrypto;
    private readonly PublicIdentityId _relayIdentityId;
    private readonly ILogger<AuthenticatedRelayEndpoint> _logger;
    private readonly IPreAuthRateLimiter _preAuthRateLimiter;
    private readonly InMemoryAuthenticatedMemberRateLimiter _uploadFormIssuanceLimiter;
    private readonly InMemoryAuthenticatedMemberRateLimiter _transferCredentialIssuanceLimiter;
    private readonly InMemoryAuthenticatedMemberRateLimiter _preKeyFetchPairLimiter;
    private readonly RelayEndpointRateLimiters _rateLimiters;

    public AuthenticatedRelayEndpoint(
        IRelayMailboxCapabilityStore capabilityStore,
        IMailboxNotificationBroker notificationBroker,
        IRelayPreKeyRepository preKeyRepository,
        ICryptoEngine cryptoEngine,
        IRelayHostingPolicyProvider policyProvider,
        ILocalRelayAssociationRepository localAssociationRepo,
        IPendingMailboxRegistrationRepository pendingRegistrationRepo,
        IAuthenticatedMemberRateLimiter rateLimiter,
        RelayEphemeralTokenStore ephemeralTokenStore,
        NativeSealedSenderAdapter sealedSenderAdapter,
        IDateTimeProvider timeProvider,
        ILogger<AuthenticatedRelayEndpoint> logger,
        PublicIdentityId relayIdentityId,
        IRelaySigningKeyProvider signingKeyProvider,
        IPreAuthRateLimiter preAuthRateLimiter,
        RelayEndpointRateLimiters rateLimiters,
        IRelayServerSecretParamsProvider? serverSecretParamsProvider = null,
        ZkgroupCryptographyService? zkgroupCrypto = null)
    {
        _capabilityStore = capabilityStore ?? throw new ArgumentNullException(nameof(capabilityStore));
        _notificationBroker = notificationBroker ?? throw new ArgumentNullException(nameof(notificationBroker));
        _preKeyRepository = preKeyRepository ?? throw new ArgumentNullException(nameof(preKeyRepository));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _policyProvider = policyProvider ?? throw new ArgumentNullException(nameof(policyProvider));
        _localAssociationRepo = localAssociationRepo ?? throw new ArgumentNullException(nameof(localAssociationRepo));
        _pendingRegistrationRepo = pendingRegistrationRepo ?? throw new ArgumentNullException(nameof(pendingRegistrationRepo));
        _rateLimiter = rateLimiter ?? throw new ArgumentNullException(nameof(rateLimiter));
        _ephemeralTokenStore = ephemeralTokenStore ?? throw new ArgumentNullException(nameof(ephemeralTokenStore));
        _sealedSenderAdapter = sealedSenderAdapter ?? throw new ArgumentNullException(nameof(sealedSenderAdapter));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _relayIdentityId = relayIdentityId.IsValid
            ? relayIdentityId
            : throw new ArgumentException("Relay identity must be a valid PublicIdentityId — the hosting exchange must set it before endpoints are constructed.", nameof(relayIdentityId));
        _signingKeyProvider = signingKeyProvider ?? throw new ArgumentNullException(nameof(signingKeyProvider));
        _preAuthRateLimiter = preAuthRateLimiter ?? throw new ArgumentNullException(nameof(preAuthRateLimiter));
        _serverSecretParamsProvider = serverSecretParamsProvider;
        _zkgroupCrypto = zkgroupCrypto;
        ArgumentNullException.ThrowIfNull(rateLimiters);
        _rateLimiters = rateLimiters;
        _uploadFormIssuanceLimiter = rateLimiters.UploadFormIssuance;
        _transferCredentialIssuanceLimiter = rateLimiters.TransferCredentialIssuance;
        _preKeyFetchPairLimiter = rateLimiters.PreKeyFetchPair;
    }

    public override async Task<GetRelayIdentityResponse> GetRelayIdentity(GetRelayIdentityRequest request, ServerCallContext context)
    {
        if (request.ChallengeNonce.Length != 32)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "challenge_nonce must be 32 bytes."));
        }

        var relayPublicKey = await _signingKeyProvider.GetSigningPublicKeyAsync(_relayIdentityId, context.CancellationToken);
        var relayPrivateKey = await _signingKeyProvider.GetSigningPrivateKeyAsync(_relayIdentityId, context.CancellationToken);
        try
        {
            if (relayPublicKey is null || relayPrivateKey is null)
            {
                throw new RpcException(new Status(StatusCode.FailedPrecondition, "Relay signing key is unavailable."));
            }

            var popMessage = new byte[RelayIdentityPopPrefix.Length + 32 + 32];
            RelayIdentityPopPrefix.CopyTo(popMessage, 0);
            relayPublicKey.Span.CopyTo(popMessage.AsSpan(RelayIdentityPopPrefix.Length, 32));
            request.ChallengeNonce.Span.CopyTo(popMessage.AsSpan(RelayIdentityPopPrefix.Length + 32, 32));

            return new GetRelayIdentityResponse
            {
                RelaySigningPublicKey = ByteString.CopyFrom(relayPublicKey.Span),
                PopSignature = ByteString.CopyFrom(_cryptoEngine.SignEd25519(relayPrivateKey.Span, popMessage))
            };
        }
        finally
        {
            relayPrivateKey?.Dispose();
        }
    }

    public override async Task<RegisterMailboxResponse> RegisterMailbox(RegisterMailboxRequest request, ServerCallContext context)
    {
        if (request.OwnerIdentityId.Length != 16 ||
            request.DeviceId == 0 ||
            request.RegistrationId is 0 or > 16383 ||
            request.DeliveryToken.Length != 16 ||
            request.DrainToken.Length != 32 ||
            (request.HasExistingDrainToken && request.ExistingDrainToken.Length != 32))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Owner identity id (16B), device id, registration id (1..16383), delivery token (16B), and drain token (32B) are required."));
        }

        if (ClientBearerSecret.Create(request.DrainToken.Span).IsFailure)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Drain token fails minimum-entropy requirements."));
        }

        if (ClientBearerSecret.Create(request.DeliveryToken.Span).IsFailure)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Delivery token fails minimum-entropy requirements."));
        }

        var ownerIdentityId = PublicIdentityId.FromBytes(request.OwnerIdentityId.Span);
        var deviceId = new DeviceId(request.DeviceId);
        var registrationId = new RegistrationId(request.RegistrationId);
        var account = new RelayDeviceAccountId(ownerIdentityId, deviceId);

        // First-time account claim requires Account-IK proof-of-possession when no prior drain token is presented.
        IdentityKey? requestIdentityKey = null;
        if (!request.HasExistingDrainToken)
        {
            if (request.IdentityKey.Length != 32 || request.PopSignature.Length != 64)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "First-time mailbox registration requires 32-byte identity_key and 64-byte pop_signature."));
            }

            var popPayload = BuildRegisterMailboxPopPayload(request.OwnerIdentityId.Span, request.DeviceId, request.RegistrationId);
            var identityKey = IdentityKey.FromSpan(request.IdentityKey.Span);
            if (!_cryptoEngine.VerifyEd25519Signature(identityKey, popPayload, request.PopSignature.Span))
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Account identity key proof-of-possession verification failed."));
            }

            requestIdentityKey = identityKey;
        }

        var policy = _policyProvider.GetPolicy();
        HttpContext? httpContext = null;
        try
        {
            httpContext = context.GetHttpContext();
        }
        catch (InvalidOperationException)
        {
            // Non-ASP.NET Core ServerCallContext (e.g. test harness)
        }

        var remoteIp = httpContext?.Connection?.RemoteIpAddress;
        bool isLoopback = remoteIp != null && IPAddress.IsLoopback(remoteIp);

        if (policy.AutoApproveLocalhost && isLoopback && await _localAssociationRepo.IsAuthorizedAsync(ownerIdentityId, context.CancellationToken))
        {
            return await ProvisionMailboxAsync(request, account, registrationId, context);
        }

        if (policy.RegistrationStrategy == RelayRegistrationStrategy.Closed)
        {
            httpContext?.Abort();
            throw new RpcException(new Status(StatusCode.Unavailable, string.Empty));
        }

        var pending = await _pendingRegistrationRepo.GetByApplicantIdentityIdAsync(ownerIdentityId, context.CancellationToken);
        if (pending != null && (pending.Status == RegistrationModerationStatus.Rejected || pending.Status == RegistrationModerationStatus.Blocked))
        {
            httpContext?.Abort();
            throw new RpcException(new Status(StatusCode.Unavailable, string.Empty));
        }

        if (policy.RegistrationStrategy == RelayRegistrationStrategy.ApprovalRequired)
        {
            if (pending != null && pending.Status == RegistrationModerationStatus.Approved)
            {
                // Approval binds the ACI to the IK proven when the row was staged —
                // a fresh PoP under a different key cannot squat the approved slot
                // (HAZ-RELAY-IDENTITY-SQUAT). Drain-token re-claims carry no IK; the
                // drain credential authenticates them at provisioning instead.
                if (!request.HasExistingDrainToken
                    && !CryptographicOperations.FixedTimeEquals(
                        pending.ApplicantIdentityKey.Span, request.IdentityKey.Span))
                {
                    throw new RpcException(new Status(StatusCode.PermissionDenied, "Approved registration is bound to a different identity key."));
                }

                return await ProvisionMailboxAsync(request, account, registrationId, context);
            }

            // Pending-backlog bound (P-3): only brand-new rows consume quota —
            // re-requests from an already-pending applicant hit the upsert
            // conflict path and keep their original row.
            if (pending == null
                && await _pendingRegistrationRepo.CountPendingByRelayIdAsync(_relayIdentityId, context.CancellationToken)
                        .ConfigureAwait(false) >= policy.MaxPendingRegistrations)
            {
                throw new RpcException(new Status(StatusCode.ResourceExhausted, "Registration queue is full."));
            }

            // Pending moderation rows bind a first-time claim's ACI to its proven IK —
            // only PoP claims stage rows; drain-token re-claims are authenticated by
            // the drain credential inside ProvisionMailboxAsync.
            if (requestIdentityKey is { } stagedKey)
            {
                var registration = new PendingMailboxRegistration(
                    _relayIdentityId,
                    ownerIdentityId,
                    stagedKey,
                    RegistrationModerationStatus.PendingApproval,
                    _timeProvider.UtcNow);

                await _pendingRegistrationRepo.SaveAsync(registration, context.CancellationToken);

                return new RegisterMailboxResponse
                {
                    Success = true,
                    RegistrationStatus = RegistrationStatusProto.RegistrationStatusPendingApproval
                };
            }
        }

        return await ProvisionMailboxAsync(request, account, registrationId, context);
    }

    private async Task<RegisterMailboxResponse> ProvisionMailboxAsync(
        RegisterMailboxRequest request,
        RelayDeviceAccountId account,
        RegistrationId registrationId,
        ServerCallContext context)
    {
        var deliveryToken = DeliveryToken.FromSpan(request.DeliveryToken.Span);
        var drainToken = DrainToken.FromSpan(request.DrainToken.Span);
        var existingDrainToken = request.HasExistingDrainToken
            ? DrainToken.FromSpan(request.ExistingDrainToken.Span)
            : null;
        // PoP claims carry the account IK for pinning at first claim and for
        // pin-matching on re-claims; drain-token rotations present no IK.
        IdentityKey? identityKey = !request.HasExistingDrainToken && request.IdentityKey.Length == 32
            ? IdentityKey.FromSpan(request.IdentityKey.Span)
            : null;

        var regResult = await _capabilityStore.RegisterDeviceAsync(
            account,
            registrationId,
            deliveryToken,
            drainToken,
            existingDrainToken,
            identityKey,
            context.CancellationToken);

        if (regResult.IsFailure)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, regResult.Error!.Description));
        }

        // Every successful claim rewrites the drain and delivery credentials — any live
        // stream authenticated under the previous tokens is revoked. This covers both
        // drain-token rotations and IK-PoP re-claims; on a brand-new row no stream can
        // have authenticated yet, so the disconnect is a no-op.
        _notificationBroker.Disconnect(account);

        var relayPublicKey = await _signingKeyProvider.GetSigningPublicKeyAsync(_relayIdentityId, context.CancellationToken);

        return new RegisterMailboxResponse
        {
            Success = true,
            RegistrationStatus = RegistrationStatusProto.RegistrationStatusApproved,
            RelaySigningPublicKey = relayPublicKey is null ? ByteString.Empty : ByteString.CopyFrom(relayPublicKey.Span)
        };
    }

    public override async Task ConnectMailboxStream(
        IAsyncStreamReader<MailboxStreamClientMessage> requestStream,
        IServerStreamWriter<MailboxStreamServerMessage> responseStream,
        ServerCallContext context)
    {
        var streamRemoteIp = ResolveRemoteIp(context);
        if (_preAuthRateLimiter.IsAuthThrottled(streamRemoteIp))
        {
            await responseStream.WriteAsync(new MailboxStreamServerMessage
            {
                AuthResult = new AuthResultProto { Authenticated = false, Reason = "Too many authentication failures from this source" },
                ServerTimeEpochMillis = CurrentEpochMillis()
            });
            return;
        }

        bool hasFirstMessage;
        using (var authCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken))
        {
            authCts.CancelAfter(MailboxStreamAuthTimeout);
            try
            {
                hasFirstMessage = await requestStream.MoveNext(authCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!context.CancellationToken.IsCancellationRequested)
            {
                // Holding a stream slot for the whole auth window without
                // authenticating counts as a failed auth — otherwise attackers can
                // pin stream slots forever without ever tripping the throttle.
                _preAuthRateLimiter.RecordAuthFailure(streamRemoteIp);
                throw new RpcException(new Status(StatusCode.DeadlineExceeded, "Timed out waiting for mailbox stream authentication."));
            }
        }

        if (!hasFirstMessage)
        {
            _preAuthRateLimiter.RecordAuthFailure(streamRemoteIp);
            return;
        }

        var clientMessage = requestStream.Current;
        if (clientMessage.PayloadCase != MailboxStreamClientMessage.PayloadOneofCase.AuthResponse)
        {
            _preAuthRateLimiter.RecordAuthFailure(streamRemoteIp);
            await responseStream.WriteAsync(new MailboxStreamServerMessage
            {
                AuthResult = new AuthResultProto { Authenticated = false, Reason = "Expected AuthResponse" },
                ServerTimeEpochMillis = CurrentEpochMillis()
            });
            return;
        }

        var authResp = clientMessage.AuthResponse;
        if (authResp.OwnerIdentityId.Length != 16 || authResp.DeviceId == 0 || authResp.DrainToken.Length != 32)
        {
            _preAuthRateLimiter.RecordAuthFailure(streamRemoteIp);
            await responseStream.WriteAsync(new MailboxStreamServerMessage
            {
                AuthResult = new AuthResultProto { Authenticated = false, Reason = "Invalid credentials" },
                ServerTimeEpochMillis = CurrentEpochMillis()
            });
            return;
        }

        var account = new RelayDeviceAccountId(
            PublicIdentityId.FromBytes(authResp.OwnerIdentityId.Span),
            new DeviceId(authResp.DeviceId));

        byte[] drainTokenBytes = authResp.DrainToken.ToByteArray();
        DrainToken presentedDrainToken;
        bool authenticated;
        try
        {
            presentedDrainToken = DrainToken.FromSpan(drainTokenBytes);
            authenticated = await _capabilityStore.VerifyDrainTokenAsync(account, presentedDrainToken, context.CancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(drainTokenBytes);
        }

        if (!authenticated)
        {
            _preAuthRateLimiter.RecordAuthFailure(streamRemoteIp);
            await responseStream.WriteAsync(new MailboxStreamServerMessage
            {
                AuthResult = new AuthResultProto { Authenticated = false, Reason = "Drain token authentication failed" },
                ServerTimeEpochMillis = CurrentEpochMillis()
            });
            return;
        }

        await responseStream.WriteAsync(new MailboxStreamServerMessage
        {
            AuthResult = new AuthResultProto { Authenticated = true },
            ServerTimeEpochMillis = CurrentEpochMillis()
        });

        var liveChannel = Channel.CreateBounded<RelayQueuedEnvelopeRecord>(
            new BoundedChannelOptions(256)
            {
                SingleWriter = false,
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait
            });

        // Displacement signal: the broker completes this channel's writer when a newer
        // stream for the same account subscribes or the stream is forcibly disconnected.
        // The wrapper turns that completion into deterministic cancellation so the
        // initial drain and both pump tasks stop promptly instead of flushing stale
        // envelopes onto a superseded stream.
        using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        var displacedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var trackedWriter = new DisplacementTrackingWriter(liveChannel.Writer, () =>
        {
            displacedSignal.TrySetResult();
            streamCts.Cancel();
        });

        using var subscription = _notificationBroker.Subscribe(account, trackedWriter);
        _logger.LogDebug("Mailbox stream authenticated.");

        // Drain persisted envelopes once from the single SQLite queue, recording sent QueueIds
        // so concurrent live pushes arriving during initial drain are never duplicated. The
        // dedup set is bounded — beyond the cap entries simply stop being tracked, which can
        // re-push an envelope but cannot grow memory unboundedly.
        var maxUnacked = _policyProvider.GetPolicy().MaxUnackedEnvelopesPerStream;
        var sentQueueIds = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var persisted = await _capabilityStore.GetEnvelopesAsync(account, streamCts.Token);
            foreach (var envelope in persisted)
            {
                streamCts.Token.ThrowIfCancellationRequested();
                if (sentQueueIds.Count >= maxUnacked || sentQueueIds.Add(envelope.QueueId.Value))
                {
                    await responseStream.WriteAsync(new MailboxStreamServerMessage
                    {
                        Envelope = ToProto(envelope),
                        ServerTimeEpochMillis = CurrentEpochMillis()
                    }, streamCts.Token);
                }
            }

            // Signal caught-up state to the client.
            await responseStream.WriteAsync(new MailboxStreamServerMessage
            {
                QueueEmpty = true,
                ServerTimeEpochMillis = CurrentEpochMillis()
            }, streamCts.Token);
        }
        catch (OperationCanceledException) when (displacedSignal.Task.IsCompleted)
        {
            throw new RpcException(new Status(StatusCode.Aborted, "Mailbox stream displaced by a newer stream for this device."));
        }

        _logger.LogDebug(
            "Mailbox stream drained {PersistedCount} persisted envelope(s)",
            sentQueueIds.Count);

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(streamCts.Token);
        var streamIdleTimeout = _policyProvider.GetPolicy().MailboxStreamIdleTimeout;
        linkedCts.CancelAfter(streamIdleTimeout);

        var readTask = Task.Run(async () =>
        {
            try
            {
                while (await requestStream.MoveNext(linkedCts.Token))
                {
                    linkedCts.CancelAfter(streamIdleTimeout);
                    var msg = requestStream.Current;
                    if (msg.PayloadCase == MailboxStreamClientMessage.PayloadOneofCase.Ack &&
                        msg.Ack.Acknowledged &&
                        !string.IsNullOrWhiteSpace(msg.Ack.QueueId))
                    {
                        var queueId = MailboxQueueId.Parse(msg.Ack.QueueId);
                        await _capabilityStore.AcknowledgeEnvelopeAsync(account, queueId, linkedCts.Token);
                    }
                }
            }
            catch (OperationCanceledException) { }
        });

        var writeTask = Task.Run(async () =>
        {
            try
            {
                while (await liveChannel.Reader.WaitToReadAsync(linkedCts.Token))
                {
                    while (liveChannel.Reader.TryRead(out var liveEnvelope))
                    {
                        var isNew = sentQueueIds.Count < maxUnacked
                            ? sentQueueIds.Add(liveEnvelope.QueueId.Value)
                            : !sentQueueIds.Contains(liveEnvelope.QueueId.Value);
                        if (!isNew)
                        {
                            continue;
                        }

                        await responseStream.WriteAsync(new MailboxStreamServerMessage
                        {
                            Envelope = ToProto(liveEnvelope),
                            ServerTimeEpochMillis = CurrentEpochMillis()
                        });
                    }
                }
            }
            catch (OperationCanceledException) { }
        });

        var winner = await Task.WhenAny(readTask, writeTask);
        _logger.LogDebug(
            "Mailbox stream ending: {Winner} task finished first (readTask faulted: {ReadFaulted}, writeTask faulted: {WriteFaulted})",
            winner == readTask ? "read" : "write",
            readTask.IsFaulted, writeTask.IsFaulted);
        linkedCts.Cancel();
        await Task.WhenAll(readTask, writeTask);

        if (displacedSignal.Task.IsCompleted)
        {
            throw new RpcException(new Status(StatusCode.Aborted, "Mailbox stream displaced by a newer stream for this device."));
        }
    }

    /// <summary>
    /// Channel writer wrapper that surfaces broker-side completion (stream displacement
    /// or forced disconnect) as a deterministic callback — ChannelReader.Completion
    /// cannot fire until buffered items drain, so the writer boundary is the only
    /// prompt signal.
    /// </summary>
    private sealed class DisplacementTrackingWriter : ChannelWriter<RelayQueuedEnvelopeRecord>
    {
        private readonly ChannelWriter<RelayQueuedEnvelopeRecord> _inner;
        private readonly Action _onCompleted;

        public DisplacementTrackingWriter(ChannelWriter<RelayQueuedEnvelopeRecord> inner, Action onCompleted)
        {
            _inner = inner;
            _onCompleted = onCompleted;
        }

        public override bool TryWrite(RelayQueuedEnvelopeRecord item) => _inner.TryWrite(item);

        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default) =>
            _inner.WaitToWriteAsync(cancellationToken);

        public override ValueTask WriteAsync(RelayQueuedEnvelopeRecord item, CancellationToken cancellationToken = default) =>
            _inner.WriteAsync(item, cancellationToken);

        public override bool TryComplete(Exception? error = null)
        {
            var completed = _inner.TryComplete(error);
            if (completed)
            {
                _onCompleted();
            }

            return completed;
        }
    }

    public override async Task<PublishPreKeyBundleResponse> PublishPreKeyBundle(PublishPreKeyBundleRequest request, ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (!policy.IsFeatureEnabled(RelayFeatureFlags.PreKeys))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "PreKeys feature is disabled on this relay."));
        }

        if (request.OwnerIdentityId.Length != 16 ||
            request.DrainToken.Length != 32 ||
            request.DeviceId == 0 ||
            request.RegistrationId is 0 or > 16383 ||
            request.IdentityKey.Length != 32 ||
            request.SignedPrekey.Length != 32 ||
            request.PrekeySignature.Length != 64 ||
            request.SignedPrekeyId == 0 ||
            request.PqLastResortPrekey == null ||
            request.PqLastResortPrekey.KeyId == 0 ||
            request.PqLastResortPrekey.PublicKey.Length != 1569 ||
            request.PqLastResortPrekey.Signature.Length != 64)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "All bundle fields are required and must have exact sizes."));
        }

        var account = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.PermissionDenied, context);

        bool allowed = await _rateLimiter.TryConsumeAsync(account.OwnerIdentityId, "PublishPreKeyBundle", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for PublishPreKeyBundle."));
        }

        var registrationId = new RegistrationId(request.RegistrationId);
        var identityKey = IdentityKey.FromSpan(request.IdentityKey.Span);

        var opks = new List<(uint KeyId, DhPublicKey Key)>();
        var seenKeyIds = new HashSet<uint>();
        foreach (var opk in request.OneTimePrekeys)
        {
            if (opk.PublicKey.Length == 32 && seenKeyIds.Add(opk.KeyId))
            {
                opks.Add((opk.KeyId, DhPublicKey.FromSpan(opk.PublicKey.Span)));
            }
        }

        var signedPreKey = DhPublicKey.FromSpan(request.SignedPrekey.Span);
        var signedPreKeySignature = DeviceLinkProof.FromSpan(request.PrekeySignature.Span);
        var signedPreKeyId = new SignedPreKeyId(request.SignedPrekeyId);

        var pqLastResort = new HostedPqOneTimePreKey(
            new PqPreKeyId(request.PqLastResortPrekey.KeyId),
            PqPreKeyPublicBytes.FromSpan(request.PqLastResortPrekey.PublicKey.Span),
            DeviceLinkProof.FromSpan(request.PqLastResortPrekey.Signature.Span));

        var pqOpks = new List<HostedPqOneTimePreKey>();
        var seenPqKeyIds = new HashSet<uint>();
        foreach (var pqOpk in request.PqOneTimePrekeys)
        {
            if (pqOpk.KeyId != 0 &&
                pqOpk.PublicKey.Length == 1569 &&
                pqOpk.Signature.Length == 64 &&
                seenPqKeyIds.Add(pqOpk.KeyId))
            {
                pqOpks.Add(new HostedPqOneTimePreKey(
                    new PqPreKeyId(pqOpk.KeyId),
                    PqPreKeyPublicBytes.FromSpan(pqOpk.PublicKey.Span),
                    DeviceLinkProof.FromSpan(pqOpk.Signature.Span)));
            }
        }

        var existing = await _preKeyRepository.GetAsync(account, context.CancellationToken);
        if (existing == null)
        {
            var bundleResult = RelayHostedPreKeyBundle.Create(
                account,
                registrationId,
                identityKey,
                signedPreKey,
                signedPreKeySignature,
                signedPreKeyId,
                opks,
                pqLastResort,
                pqOpks,
                policy,
                _cryptoEngine);

            if (bundleResult.IsFailure)
            {
                return new PublishPreKeyBundleResponse { Success = false };
            }

            await _preKeyRepository.SaveAsync(bundleResult.Value!, context.CancellationToken);
        }
        else
        {
            if (!CryptographicOperations.FixedTimeEquals(existing.IdentityKey.Span, identityKey.Span))
            {
                return new PublishPreKeyBundleResponse { Success = false };
            }

            var updateReg = existing.UpdateRegistrationId(registrationId);
            if (updateReg.IsFailure)
            {
                return new PublishPreKeyBundleResponse { Success = false };
            }

            var updateSpk = existing.UpdateSignedPreKey(signedPreKey, signedPreKeySignature, signedPreKeyId, policy, _cryptoEngine);
            if (updateSpk.IsFailure)
            {
                return new PublishPreKeyBundleResponse { Success = false };
            }

            var updatePqSpk = existing.UpdatePqLastResortPreKey(pqLastResort, policy, _cryptoEngine);
            if (updatePqSpk.IsFailure)
            {
                return new PublishPreKeyBundleResponse { Success = false };
            }

            var existingKeyIds = new HashSet<uint>(existing.OneTimePreKeys.Select(k => k.KeyId));
            var newOpks = opks.Where(k => !existingKeyIds.Contains(k.KeyId)).ToList();
            if (existing.ReplenishOneTimePreKeys(newOpks, policy).IsFailure)
            {
                return new PublishPreKeyBundleResponse { Success = false };
            }

            var existingPqKeyIds = new HashSet<uint>(existing.PqOneTimePreKeys.Select(k => k.KeyId.Value));
            var newPqOpks = pqOpks.Where(k => !existingPqKeyIds.Contains(k.KeyId.Value)).ToList();
            if (existing.ReplenishPqOneTimePreKeys(newPqOpks, policy, _cryptoEngine).IsFailure)
            {
                return new PublishPreKeyBundleResponse { Success = false };
            }

            await _preKeyRepository.SaveAsync(existing, context.CancellationToken);
        }

        return new PublishPreKeyBundleResponse { Success = true };
    }

    public override async Task<GetPreKeyStatusResponse> GetPreKeyStatus(GetPreKeyStatusRequest request, ServerCallContext context)
    {
        var account = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.PermissionDenied, context);

        bool allowed = await _rateLimiter.TryConsumeAsync(account.OwnerIdentityId, "GetPreKeyStatus", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for GetPreKeyStatus."));
        }

        var bundle = await _preKeyRepository.GetAsync(account, context.CancellationToken);

        if (bundle == null)
        {
            return new GetPreKeyStatusResponse { Found = false };
        }

        return new GetPreKeyStatusResponse
        {
            Found = true,
            OneTimePrekeyCount = (uint)bundle.AvailableOneTimePreKeyCount,
            SignedPrekeyId = bundle.SignedPreKeyId.Value,
            PqOneTimePrekeyCount = (uint)bundle.AvailablePqOneTimePreKeyCount
        };
    }

    public override async Task<PreKeyBundleProto> FetchPreKeyBundle(FetchPreKeyBundleRequestProto request, ServerCallContext context)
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

        var callerAccount = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.Unauthenticated, context);

        bool allowed = await _rateLimiter.TryConsumeAsync(callerAccount.OwnerIdentityId, "FetchPreKeyBundle", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for FetchPreKeyBundle."));
        }

        var targetOwnerId = PublicIdentityId.FromBytes(request.TargetIdentityId.Span);
        // Blinded pair bucket: the limiter key is HMAC-SHA256(blind, caller‖target), so no
        // cleartext caller→target ACI edge is retained in RAM (metadata minimization).
        Span<byte> pairPreimage = stackalloc byte[32];
        callerAccount.OwnerIdentityId.Value.TryWriteBytes(pairPreimage);
        targetOwnerId.Value.TryWriteBytes(pairPreimage[16..]);
        var pairId = PublicIdentityId.FromBytes(
            HMACSHA256.HashData(_rateLimiters.PairKeyBlind, pairPreimage).AsSpan(0, 16));
        bool pairAllowed = await _preKeyFetchPairLimiter.TryConsumeAsync(
            pairId, "prekey.fetch", ct: context.CancellationToken);
        if (!pairAllowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for FetchPreKeyBundle to this target."));
        }

        RelayDeviceAccountId targetAccount;
        if (request.HasTargetDeviceId)
        {
            targetAccount = new RelayDeviceAccountId(targetOwnerId, new DeviceId(request.TargetDeviceId));
        }
        else
        {
            var bundles = await _preKeyRepository.GetAllForAccountAsync(targetOwnerId, context.CancellationToken);
            var selected = bundles.FirstOrDefault(b => b.DeviceId == DeviceId.Primary)
                ?? bundles.OrderBy(b => b.DeviceId.Value).FirstOrDefault();
            if (selected == null)
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Target pre-key bundle not found."));
            }

            targetAccount = selected.Account;
        }

        var hostedBefore = await _preKeyRepository.GetAsync(targetAccount, context.CancellationToken);
        var consumed = await _preKeyRepository.ConsumePreKeyBundleAsync(targetAccount, context.CancellationToken);
        if (consumed == null || hostedBefore == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Target pre-key bundle not found."));
        }

        var response = new PreKeyBundleProto
        {
            IdentityKey = ByteString.CopyFrom(consumed.IdentityKey.Span),
            SignedPrekey = ByteString.CopyFrom(consumed.SignedPreKey.Span),
            PrekeySignature = ByteString.CopyFrom(consumed.SignedPreKeySignature.Span),
            SignedPrekeyId = consumed.SignedPreKeyId.Value,
            PqPrekeyId = consumed.PqPreKeyId.Value,
            PqPrekey = ByteString.CopyFrom(consumed.PqPreKeyPublic.Span),
            PqPrekeySignature = ByteString.CopyFrom(consumed.PqPreKeySignature.Span),
            DeviceId = targetAccount.DeviceId.Value,
            RegistrationId = hostedBefore.RegistrationId.Value
        };

        if (consumed.OneTimePreKey != null)
        {
            response.OneTimePrekey = ByteString.CopyFrom(consumed.OneTimePreKey.Span);
            response.OneTimePrekeyId = consumed.OneTimePreKeyId;
        }

        return response;
    }

    public override async Task<EnqueueMailboxResponseProto> SendInitialHandshake(SendInitialHandshakeRequestProto request, ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (request.RecipientIdentityId.Length != 16 || request.RecipientDeviceId == 0 || request.RecipientRegistrationId is 0 or > 16383)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Recipient identity id (16B), device id, and registration id (1..16383) are required."));
        }

        var callerAccount = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.Unauthenticated, context);

        bool allowed = await _rateLimiter.TryConsumeAsync(callerAccount.OwnerIdentityId, "SendInitialHandshake", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for SendInitialHandshake."));
        }

        if (request.EnvelopePayload.IsEmpty || request.EnvelopePayload.Length > policy.MaxMailboxBytes)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Envelope size exceeds relay mailbox quota."));
        }

        var recipientAccount = new RelayDeviceAccountId(
            PublicIdentityId.FromBytes(request.RecipientIdentityId.Span),
            new DeviceId(request.RecipientDeviceId));
        var now = _timeProvider.UtcNow;
        var envelope = new MailboxEnvelope(
            EnvelopeId.New(),
            recipientAccount,
            request.EnvelopePayload.ToByteArray(),
            now,
            now.Add(policy.EnvelopeTtl));

        var result = await _capabilityStore.EnqueueAuthenticatedInitialAsync(
            recipientAccount,
            new RegistrationId(request.RecipientRegistrationId),
            envelope,
            envelopeType: 1u,
            policy.MaxMailboxBytes,
            context.CancellationToken);

        if (result.IsFailure)
        {
            var statusCode = result.Error!.Code == "MAILBOX_QUOTA_EXCEEDED"
                ? StatusCode.ResourceExhausted
                : StatusCode.PermissionDenied;
            throw new RpcException(new Status(statusCode, result.Error.Description));
        }

        if (result.Value != null)
        {
            var mismatch = result.Value;
            var mismatchProto = new MismatchedDevicesProto();
            foreach (var d in mismatch.MissingDevices) mismatchProto.MissingDevices.Add(d.Value);
            foreach (var d in mismatch.ExtraDevices) mismatchProto.ExtraDevices.Add(d.Value);
            foreach (var d in mismatch.StaleDevices) mismatchProto.StaleDevices.Add(d.Value);

            return new EnqueueMailboxResponseProto
            {
                Success = false,
                ErrorMessage = "MISMATCHED_DEVICES",
                MismatchedDevices = mismatchProto
            };
        }

        return new EnqueueMailboxResponseProto { Success = true };
    }

    public override async Task<IssueAuthCredentialResponse> IssueAuthCredential(IssueAuthCredentialRequest request, ServerCallContext context)
    {
        if (_serverSecretParamsProvider == null || _zkgroupCrypto == null)
        {
            throw new RpcException(new Status(StatusCode.Unimplemented, "Credential issuance is not configured on this relay."));
        }

        if (request.RedemptionTimeEpochSeconds % 86400 != 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Redemption time must be aligned to UTC midnight."));
        }

        var callerAccount = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.Unauthenticated, context);

        bool allowed = await _rateLimiter.TryConsumeAsync(callerAccount.OwnerIdentityId, "IssueAuthCredential", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for IssueAuthCredential."));
        }

        var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);

        var issuance = _zkgroupCrypto.IssueAuthCredential(callerAccount.OwnerIdentityId, request.RedemptionTimeEpochSeconds, serverSecretParams);
        if (issuance.IsFailure)
        {
            throw new RpcException(new Status(StatusCode.Internal, issuance.Error!.Code));
        }

        var serverPublicParams = _zkgroupCrypto.GetServerPublicParams(serverSecretParams);

        return new IssueAuthCredentialResponse
        {
            ServerPublicParams = ByteString.CopyFrom(serverPublicParams.Span),
            AuthCredentialResponse = ByteString.CopyFrom(issuance.Value!.Span)
        };
    }

    public override async Task<GetDeliveryCertificateResponse> GetDeliveryCertificate(GetDeliveryCertificateRequest request, ServerCallContext context)
    {
        var callerAccount = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.Unauthenticated, context);

        bool allowed = await _rateLimiter.TryConsumeAsync(callerAccount.OwnerIdentityId, "GetDeliveryCertificate", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for GetDeliveryCertificate."));
        }

        var hostedBundle = await _preKeyRepository.GetAsync(callerAccount, context.CancellationToken);
        if (hostedBundle == null)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Caller device has no hosted identity key bundle."));
        }

        var relayPrivateKey = await _signingKeyProvider.GetSigningPrivateKeyAsync(_relayIdentityId, context.CancellationToken);
        if (relayPrivateKey == null)
        {
            throw new RpcException(new Status(StatusCode.Internal, "Relay signing key pair is unavailable."));
        }

        try
        {
            var relayPublicKey = await _signingKeyProvider.GetSigningPublicKeyAsync(_relayIdentityId, context.CancellationToken);
            if (relayPublicKey == null)
            {
                throw new RpcException(new Status(StatusCode.Internal, "Relay signing public key is unavailable."));
            }
            var serverCert = _sealedSenderAdapter.CreateServerCertificate(
                keyId: 1u,
                relayPublicKey.Span,
                relayPrivateKey.Span);

            var expiresAtUnixMs = (ulong)_timeProvider.UtcNow.Add(SenderCertificateTtl).ToUnixTimeMilliseconds();
            var senderCert = _sealedSenderAdapter.CreateSenderCertificate(
                callerAccount.OwnerIdentityId.ToByteArray(),
                checked((byte)callerAccount.DeviceId.Value),
                hostedBundle.IdentityKey.Span,
                expiresAtUnixMs,
                serverCert,
                relayPrivateKey.Span);

            return new GetDeliveryCertificateResponse
            {
                SenderCertificate = ByteString.CopyFrom(senderCert)
            };
        }
        finally
        {
            relayPrivateKey.Zeroize();
        }
    }

    public override async Task<GetUploadFormResponse> GetUploadForm(GetUploadFormRequest request, ServerCallContext context)
    {
        var policy = _policyProvider.GetPolicy();
        if (request.MaxBytes < 1 || request.MaxBytes > policy.MaxUploadBlobBytes)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"max_bytes must be in 1..{policy.MaxUploadBlobBytes}."));
        }

        var callerAccount = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.Unauthenticated, context);

        bool allowed = await _uploadFormIssuanceLimiter.TryConsumeAsync(callerAccount.OwnerIdentityId, "GetUploadForm", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for GetUploadForm."));
        }

        var issued = _ephemeralTokenStore.IssueUploadFormToken(request.MaxBytes);
        if (issued.IsFailure)
        {
            var statusCode = issued.Error!.Code == "UPLOAD_TOKEN_CAPACITY_EXCEEDED"
                ? StatusCode.ResourceExhausted
                : StatusCode.InvalidArgument;
            throw new RpcException(new Status(statusCode, issued.Error.Description));
        }

        return new GetUploadFormResponse
        {
            UploadToken = ByteString.CopyFrom(issued.Value!)
        };
    }

    public override async Task<GetTransferRelayCredentialResponse> GetTransferRelayCredential(GetTransferRelayCredentialRequest request, ServerCallContext context)
    {
        var callerAccount = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.Unauthenticated, context);

        bool allowed = await _transferCredentialIssuanceLimiter.TryConsumeAsync(callerAccount.OwnerIdentityId, "GetTransferRelayCredential", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for GetTransferRelayCredential."));
        }

        var issued = _ephemeralTokenStore.IssueTransferCredential();
        if (issued.IsFailure)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, issued.Error!.Description));
        }

        return new GetTransferRelayCredentialResponse
        {
            RelayTransferCredential = ByteString.CopyFrom(issued.Value.Token),
            ExpiresAtUtc = Timestamp.FromDateTimeOffset(issued.Value.ExpiresAtUtc)
        };
    }

    public override async Task<GetDeviceProvisioningCodeResponse> GetDeviceProvisioningCode(GetDeviceProvisioningCodeRequest request, ServerCallContext context)
    {
        var callerAccount = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.Unauthenticated, context);

        if (callerAccount.DeviceId != DeviceId.Primary)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Provisioning codes may only be issued to the primary device."));
        }

        bool allowed = await _rateLimiter.TryConsumeAsync(callerAccount.OwnerIdentityId, "GetDeviceProvisioningCode", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for GetDeviceProvisioningCode."));
        }

        var issued = _ephemeralTokenStore.IssueDeviceProvisioningCode(callerAccount.OwnerIdentityId);
        if (issued.IsFailure)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, issued.Error!.Description));
        }

        return new GetDeviceProvisioningCodeResponse
        {
            ProvisioningCode = issued.Value!
        };
    }

    public override async Task<LinkDeviceResponse> LinkDevice(LinkDeviceRequest request, ServerCallContext context)
    {
        if (request.OwnerIdentityId.Length != 16 ||
            string.IsNullOrWhiteSpace(request.ProvisioningCode) ||
            request.NewDeviceId == 0 ||
            request.NewRegistrationId is 0 or > 16383 ||
            request.NewDrainToken.Length != 32)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Owner identity id (16B), provisioning code, new device id, registration id (1..16383), and new drain token (32B) are required."));
        }

        if (ClientBearerSecret.Create(request.NewDrainToken.Span).IsFailure)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "New drain token fails minimum-entropy requirements."));
        }

        var ownerIdentityId = PublicIdentityId.FromBytes(request.OwnerIdentityId.Span);
        bool allowed = _preAuthRateLimiter.TryConsume(ResolveRemoteIp(context));
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for LinkDevice."));
        }

        var maxDevicesPerAccount = _policyProvider.GetPolicy().MaxDevicesPerAccount;

        // Quota pre-check before burning the single-use provisioning code — an
        // at-capacity account must not consume the code the caller will need after
        // unlinking a device. The store re-enforces the cap atomically under its
        // registration lock; this check only preserves the code.
        var devices = await _capabilityStore.ListDevicesAsync(ownerIdentityId, context.CancellationToken);
        if (devices.All(d => d.DeviceId.Value != request.NewDeviceId) && devices.Count >= maxDevicesPerAccount)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Account has reached the maximum number of linked devices."));
        }

        var consumed = _ephemeralTokenStore.TryConsumeDeviceProvisioningCode(request.ProvisioningCode, ownerIdentityId);
        if (consumed.IsFailure)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, consumed.Error!.Description));
        }

        var linkResult = await _capabilityStore.LinkDeviceAsync(
            ownerIdentityId,
            new DeviceId(request.NewDeviceId),
            new RegistrationId(request.NewRegistrationId),
            DrainToken.FromSpan(request.NewDrainToken.Span),
            maxDevicesPerAccount,
            context.CancellationToken);

        if (linkResult.IsFailure)
        {
            var statusCode = linkResult.Error!.Code == "DEVICE_LIMIT_REACHED"
                ? StatusCode.ResourceExhausted
                : StatusCode.FailedPrecondition;
            throw new RpcException(new Status(statusCode, linkResult.Error.Description));
        }

        return new LinkDeviceResponse { Success = true };
    }

    public override async Task<UnlinkDeviceResponse> UnlinkDevice(UnlinkDeviceRequest request, ServerCallContext context)
    {
        if (request.TargetDeviceId == 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Target device id is required."));
        }

        var callerAccount = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.Unauthenticated, context);

        bool allowed = await _rateLimiter.TryConsumeAsync(callerAccount.OwnerIdentityId, "UnlinkDevice", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for UnlinkDevice."));
        }

        var targetAccount = new RelayDeviceAccountId(callerAccount.OwnerIdentityId, new DeviceId(request.TargetDeviceId));

        // Signal DeviceController.removeDevice parity: nobody unlinks the primary
        // device (account suicide is DeleteAccount's job), and a secondary device
        // may only unlink itself — only the primary unlinks other secondaries.
        if (targetAccount.DeviceId == DeviceId.Primary ||
            (callerAccount.DeviceId != DeviceId.Primary && targetAccount.DeviceId != callerAccount.DeviceId))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "This device is not permitted to unlink the target device."));
        }

        await _capabilityStore.UnlinkDeviceAsync(targetAccount, context.CancellationToken);
        await _preKeyRepository.DeleteAsync(targetAccount, context.CancellationToken);
        _notificationBroker.Disconnect(targetAccount);

        return new UnlinkDeviceResponse { Success = true };
    }

    public override async Task<ListDevicesResponse> ListDevices(ListDevicesRequest request, ServerCallContext context)
    {
        var callerAccount = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.Unauthenticated, context);

        bool allowed = await _rateLimiter.TryConsumeAsync(callerAccount.OwnerIdentityId, "ListDevices", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for ListDevices."));
        }

        var devices = await _capabilityStore.ListDevicesAsync(callerAccount.OwnerIdentityId, context.CancellationToken);

        var response = new ListDevicesResponse();
        foreach (var (deviceId, registrationId) in devices.OrderBy(d => d.DeviceId.Value))
        {
            response.Devices.Add(new LinkedDeviceProto
            {
                DeviceId = deviceId.Value,
                RegistrationId = registrationId.Value
            });
        }

        return response;
    }

    public override async Task<DeleteAccountResponse> DeleteAccount(DeleteAccountRequest request, ServerCallContext context)
    {
        if (request.PopSignature.Length != 64)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "64-byte Account-IK pop_signature is required."));
        }

        var callerAccount = await AuthenticateDeviceAsync(request.OwnerIdentityId, request.DeviceId, request.DrainToken, StatusCode.Unauthenticated, context);

        if (callerAccount.DeviceId != DeviceId.Primary)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Only the primary device may delete the account."));
        }

        bool allowed = await _rateLimiter.TryConsumeAsync(callerAccount.OwnerIdentityId, "DeleteAccount", ct: context.CancellationToken);
        if (!allowed)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Rate limit exceeded for DeleteAccount."));
        }

        var nowUnix = _timeProvider.UtcNow.ToUnixTimeSeconds();
        var deltaSeconds = Math.Abs(nowUnix - (long)request.TimestampUnixSeconds);
        if (deltaSeconds > (long)DeleteAccountClockSkew.TotalSeconds)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "DeleteAccount timestamp outside allowed ±5 minute clock skew window."));
        }

        var accountBundles = await _preKeyRepository.GetAllForAccountAsync(callerAccount.OwnerIdentityId, context.CancellationToken);
        var accountIdentityKey = accountBundles.FirstOrDefault()?.IdentityKey;
        if (accountIdentityKey == null)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Account identity key is not registered on this relay."));
        }

        var popPayload = BuildDeleteAccountPopPayload(request.OwnerIdentityId.Span, request.TimestampUnixSeconds);
        if (!_cryptoEngine.VerifyEd25519Signature(accountIdentityKey, popPayload, request.PopSignature.Span))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "DeleteAccount Account-IK proof-of-possession verification failed."));
        }

        var devices = await _capabilityStore.ListDevicesAsync(callerAccount.OwnerIdentityId, context.CancellationToken);

        await _capabilityStore.DeleteAccountAsync(callerAccount.OwnerIdentityId, context.CancellationToken);
        foreach (var bundle in accountBundles)
        {
            await _preKeyRepository.DeleteAsync(bundle.Account, context.CancellationToken);
        }

        await _pendingRegistrationRepo.DeleteByApplicantAsync(callerAccount.OwnerIdentityId, context.CancellationToken);

        foreach (var (deviceId, _) in devices)
        {
            _notificationBroker.Disconnect(new RelayDeviceAccountId(callerAccount.OwnerIdentityId, deviceId));
        }

        return new DeleteAccountResponse { Success = true };
    }

    private async Task<RelayDeviceAccountId> AuthenticateDeviceAsync(
        ByteString ownerIdentityIdBytes,
        uint deviceIdValue,
        ByteString drainTokenBytes,
        StatusCode failureStatusCode,
        ServerCallContext context)
    {
        if (ownerIdentityIdBytes.Length != 16 || deviceIdValue == 0 || drainTokenBytes.Length != 32)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Owner identity id (16B), device id, and drain token (32B) are required."));
        }

        var remoteIp = ResolveRemoteIp(context);
        if (_preAuthRateLimiter.IsAuthThrottled(remoteIp))
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Too many authentication failures from this source."));
        }

        var account = new RelayDeviceAccountId(
            PublicIdentityId.FromBytes(ownerIdentityIdBytes.Span),
            new DeviceId(deviceIdValue));

        byte[] rawDrainToken = drainTokenBytes.ToByteArray();
        try
        {
            bool valid = await _capabilityStore.VerifyDrainTokenAsync(account, DrainToken.FromSpan(rawDrainToken), context.CancellationToken);
            if (!valid)
            {
                _preAuthRateLimiter.RecordAuthFailure(remoteIp);
                throw new RpcException(new Status(failureStatusCode, "Invalid drain token capability."));
            }

            return account;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawDrainToken);
        }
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

    private ulong CurrentEpochMillis() => (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();

    internal static byte[] BuildRegisterMailboxPopPayload(ReadOnlySpan<byte> ownerIdentityId16, uint deviceId, uint registrationId)
    {
        var payload = new byte[RegisterMailboxPopPrefix.Length + 16 + 4 + 4];
        RegisterMailboxPopPrefix.CopyTo(payload, 0);
        ownerIdentityId16.CopyTo(payload.AsSpan(RegisterMailboxPopPrefix.Length, 16));
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(RegisterMailboxPopPrefix.Length + 16, 4), deviceId);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(RegisterMailboxPopPrefix.Length + 20, 4), registrationId);
        return payload;
    }

    private static byte[] BuildDeleteAccountPopPayload(ReadOnlySpan<byte> ownerIdentityId16, ulong timestampUnixSeconds)
    {
        var payload = new byte[DeleteAccountPopPrefix.Length + 16 + 8];
        DeleteAccountPopPrefix.CopyTo(payload, 0);
        ownerIdentityId16.CopyTo(payload.AsSpan(DeleteAccountPopPrefix.Length, 16));
        BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(DeleteAccountPopPrefix.Length + 16, 8), timestampUnixSeconds);
        return payload;
    }

    private static QueuedSealedEnvelopeProto ToProto(RelayQueuedEnvelopeRecord record) => new()
    {
        QueueId = record.QueueId.Value,
        EnvelopePayload = ByteString.CopyFrom(record.EnvelopePayload.Span),
        EnqueuedAtUtc = Timestamp.FromDateTimeOffset(record.EnqueuedAtUtc),
        EnvelopeType = record.EnvelopeType
    };
}
