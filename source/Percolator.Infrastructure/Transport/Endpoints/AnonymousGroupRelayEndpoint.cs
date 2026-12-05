namespace Percolator.Infrastructure.Transport.Endpoints;

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Channels;
using System.Threading.Tasks;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Security;

/// <summary>
/// Blind relay endpoint for Signal Groups V2. The relay persists only the opaque encrypted
/// roster blob, the current revision, and the group public params — zero roster contents,
/// zero routing tables. Roster mutations are authorized through <see cref="IZkGroupVerifier"/>
/// proof classes; message fan-out targets are supplied transiently by the sender per dispatch
/// and discarded immediately after mailbox enqueue (session-flow §6.1, §8.3).
/// </summary>
public sealed class AnonymousGroupRelayEndpoint : AnonymousGroupRelayService.AnonymousGroupRelayServiceBase
{
    private sealed record GroupSubscriber(
        Guid Id,
        BlindedRoutingToken? RoutingToken,
        ChannelWriter<GroupStreamServerMessage> Writer);

    private readonly IRelayLedgerRepository _ledgerRepository;
    private readonly IZkGroupVerifier _zkGroupVerifier;
    private readonly IRelayMailboxCapabilityStore _mailboxStore;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IRelayServerSecretParamsProvider _serverSecretParamsProvider;
    private readonly Domain.Identities.PublicIdentityId _relayIdentityId;
    private readonly ConcurrentDictionary<ChannelId, ConcurrentDictionary<Guid, GroupSubscriber>> _subscribers = new();

    // Endpoint instances are scoped per-RPC, so mutation serialization must be process-wide.
    // The embedded relay is single-process over SQLite (itself single-writer), so a keyed
    // semaphore makes the load -> revision-check -> commit -> save sequence atomic per group:
    // concurrent mutations against the same base epoch can no longer both pass the in-memory
    // revision check and silently overwrite each other.
    private static readonly ConcurrentDictionary<ChannelId, SemaphoreSlim> MutationLocks = new();

    public AnonymousGroupRelayEndpoint(
        IRelayLedgerRepository ledgerRepository,
        IZkGroupVerifier zkGroupVerifier,
        IRelayMailboxCapabilityStore mailboxStore,
        ILocalIdentityKeyStore identityKeyStore,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        IRelayServerSecretParamsProvider serverSecretParamsProvider,
        Domain.Identities.PublicIdentityId? relayIdentityId = null)
    {
        _ledgerRepository = ledgerRepository ?? throw new ArgumentNullException(nameof(ledgerRepository));
        _zkGroupVerifier = zkGroupVerifier ?? throw new ArgumentNullException(nameof(zkGroupVerifier));
        _mailboxStore = mailboxStore ?? throw new ArgumentNullException(nameof(mailboxStore));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _serverSecretParamsProvider = serverSecretParamsProvider ?? throw new ArgumentNullException(nameof(serverSecretParamsProvider));
        _relayIdentityId = relayIdentityId ?? Domain.Identities.PublicIdentityId.New();
    }

    private static ChannelId ParseConversationId(ByteString conversationId)
    {
        return ChannelId.FromBytes(conversationId.Span);
    }

    public override async Task<CreateGroupResponse> CreateGroup(CreateGroupRequest request, ServerCallContext context)
    {
        if (request.ConversationId.Length != 16)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Conversation ID must be 16 bytes."));
        }

        if (request.EncryptedGenesisBlob.IsEmpty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted genesis blob cannot be empty."));
        }

        if (request.ZkPublicParams.Length < 1 || request.ZkPublicParams.Length > 500)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "ZkPublicParams must be between 1 and 500 bytes."));
        }

        var channelId = ParseConversationId(request.ConversationId);
        var genesisBlob = EncryptedEntriesBlob.FromSpan(request.EncryptedGenesisBlob.Span);
        var publicParams = ZkGroupPublicParams.FromSpan(request.ZkPublicParams.Span);

        if (request.AdminUuidCiphertexts.Count == 0 || request.AdminUuidCiphertexts.Any(c => c.Length != 65))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Genesis admin set must contain 65-byte encrypted UUID ciphertexts."));
        }

        var adminCiphertexts = request.AdminUuidCiphertexts.Select(c => UuidCiphertextBytes.FromSpan(c.Span)).ToHashSet();
        var activeCiphertexts = request.ActiveUuidCiphertexts.Select(c => UuidCiphertextBytes.FromSpan(c.Span)).ToHashSet();
        var pendingCiphertexts = request.PendingUuidCiphertexts.Select(c => UuidCiphertextBytes.FromSpan(c.Span)).ToHashSet();

        var creatorPresentation = ZkPresentationBytes.FromSpan(request.ZkPresentationProof.Span);
        var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);

        // Genesis is authorized by the creator's zkgroup presentation: the verified creator
        // ciphertext must appear in both the admin and active sets, preventing unauthenticated
        // group-creation spam (zero plaintext identities ever reach the relay).
        var createResult = RelayGroupLedger.CreateGenesis(
            channelId,
            _relayIdentityId,
            genesisBlob,
            publicParams,
            adminCiphertexts,
            activeCiphertexts,
            pendingCiphertexts,
            creatorPresentation,
            serverSecretParams,
            _zkGroupVerifier,
            _timeProvider);

        if (createResult.IsFailure)
        {
            var statusCode = createResult.Error!.Code is "INVALID_ZK_PROOF" or "CREATOR_NOT_IN_ROLE_SETS"
                ? StatusCode.PermissionDenied
                : StatusCode.InvalidArgument;
            throw new RpcException(new Status(statusCode, createResult.Error!.Description));
        }

        var ledger = createResult.Value!;
        await _ledgerRepository.SaveAsync(ledger, context.CancellationToken);

        return new CreateGroupResponse
        {
            Created = true,
            CurrentEpoch = ledger.CurrentEpoch.Value
        };
    }

    public override async Task<FetchGroupStateResponse> FetchGroupState(FetchGroupStateRequest request, ServerCallContext context)
    {
        if (request.ConversationId.Length != 16)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Conversation ID must be 16 bytes."));
        }

        if (request.ZkPresentationProof.Length < 64)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "INVALID_ZK_PROOF"));
        }

        var channelId = ParseConversationId(request.ConversationId);
        var ledger = await _ledgerRepository.GetByChannelIdAsync(channelId, context.CancellationToken);
        if (ledger == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Group not found."));
        }

        var proof = ZkPresentationBytes.FromSpan(request.ZkPresentationProof.Span);
        var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);
        var verifyResult = ledger.VerifyReadAccess(proof, serverSecretParams, _zkGroupVerifier, _timeProvider);
        if (verifyResult.IsFailure)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "INVALID_ZK_PROOF"));
        }

        return new FetchGroupStateResponse
        {
            CurrentEpoch = ledger.CurrentEpoch.Value,
            EncryptedRosterBlob = ByteString.CopyFrom(ledger.EncryptedRosterBlob.Span),
            ZkPublicParams = ByteString.CopyFrom(ledger.PublicParams.Span)
        };
    }

    public override async Task<CommitRosterMutationResponse> CommitRosterMutation(CommitRosterMutationRequest request, ServerCallContext context)
    {
        if (request.ConversationId.Length != 16)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Conversation ID must be 16 bytes."));
        }

        var mutationKind = MapMutationAction(request.MutationAction);
        if (mutationKind == null)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown or unspecified mutation action."));
        }

        if (request.NewRosterBlob.IsEmpty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "New roster blob cannot be empty."));
        }

        var channelId = ParseConversationId(request.ConversationId);
        var mutationLock = MutationLocks.GetOrAdd(channelId, _ => new SemaphoreSlim(1, 1));
        await mutationLock.WaitAsync(context.CancellationToken);
        try
        {
            var ledger = await _ledgerRepository.GetByChannelIdAsync(channelId, context.CancellationToken);
            if (ledger == null)
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Group not found."));
            }

            var newBlob = EncryptedEntriesBlob.FromSpan(request.NewRosterBlob.Span);
            var proof = ZkPresentationBytes.FromSpan(request.ZkPresentationProof.Span);
            var baseEpoch = new EpochNumber(request.BaseEpoch);

            // The revision check (baseEpoch == CurrentEpoch), mutation commit, and persistence
            // are serialized per channel by the mutation lock: a concurrent commit at the same
            // base epoch observes the bumped revision and deterministically fails with
            // EPOCH_CONFLICT instead of silently overwriting the winner's roster.
            var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);

            HashSet<UuidCiphertextBytes>? newAdmin = null;
            HashSet<UuidCiphertextBytes>? newActive = null;
            HashSet<UuidCiphertextBytes>? newPending = null;
            if (request.AdminUuidCiphertexts.Count > 0 || request.ActiveUuidCiphertexts.Count > 0 || request.PendingUuidCiphertexts.Count > 0)
            {
                if (request.AdminUuidCiphertexts.Any(c => c.Length != 65) ||
                    request.ActiveUuidCiphertexts.Any(c => c.Length != 65) ||
                    request.PendingUuidCiphertexts.Any(c => c.Length != 65))
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Role-set ciphertexts must be exactly 65 bytes."));
                }

                newAdmin = request.AdminUuidCiphertexts.Select(c => UuidCiphertextBytes.FromSpan(c.Span)).ToHashSet();
                newActive = request.ActiveUuidCiphertexts.Select(c => UuidCiphertextBytes.FromSpan(c.Span)).ToHashSet();
                newPending = request.PendingUuidCiphertexts.Select(c => UuidCiphertextBytes.FromSpan(c.Span)).ToHashSet();
            }

            var result = ledger.CommitMutation(
                baseEpoch,
                mutationKind.Value,
                newBlob,
                proof,
                serverSecretParams,
                _zkGroupVerifier,
                _timeProvider,
                newAdmin,
                newActive,
                newPending);
            if (result.IsFailure)
            {
                if (result.Error!.Code == "EPOCH_CONFLICT")
                {
                    throw new RpcException(new Status(StatusCode.Aborted, "EPOCH_CONFLICT"));
                }
                if (result.Error.Code == "INVALID_ZK_PROOF")
                {
                    throw new RpcException(new Status(StatusCode.PermissionDenied, "INVALID_ZK_PROOF"));
                }
                throw new RpcException(new Status(StatusCode.InvalidArgument, result.Error.Description));
            }

            await _ledgerRepository.SaveAsync(ledger, context.CancellationToken);

            BroadcastMessage(channelId, new GroupStreamServerMessage
            {
                Mutation = new EpochMutationNotification
                {
                    ConversationId = request.ConversationId,
                    NewEpoch = ledger.CurrentEpoch.Value
                }
            });

            // Counter-sign the committed change with the relay identity key, binding
            // channelId || new_revision || change_actions (session-flow §7.5).
            var changeActions = request.ChangeActions.ToByteArray();
            var serverSignature = await SignGroupChangeAsync(channelId, ledger.CurrentEpoch, changeActions, context.CancellationToken);

            return new CommitRosterMutationResponse
            {
                Committed = true,
                NewRevision = ledger.CurrentEpoch.Value,
                ChangeActions = ByteString.CopyFrom(changeActions),
                ServerSignature = ByteString.CopyFrom(serverSignature)
            };
        }
        finally
        {
            mutationLock.Release();
        }
    }

    public override async Task<DispatchGroupMessageResponse> DispatchGroupMessage(DispatchGroupMessageRequest request, ServerCallContext context)
    {
        if (request.ConversationId.Length != 16)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Conversation ID must be 16 bytes."));
        }

        if (request.Ciphertext.IsEmpty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Group dispatch ciphertext cannot be empty."));
        }

        var channelId = ParseConversationId(request.ConversationId);
        var ledger = await _ledgerRepository.GetByChannelIdAsync(channelId, context.CancellationToken);
        if (ledger == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Group not found."));
        }

        var proof = ZkPresentationBytes.FromSpan(request.ZkPresentationProof.Span);
        var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);
        var verifyResult = ledger.VerifyDispatchAccess(proof, serverSecretParams, _zkGroupVerifier, _timeProvider);
        if (verifyResult.IsFailure)
        {
            if (verifyResult.Error!.Code is "INVALID_ZK_PROOF" or "UNAUTHORIZED_DISPATCH")
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, verifyResult.Error.Description));
            }
            throw new RpcException(new Status(StatusCode.InvalidArgument, verifyResult.Error.Description));
        }

        await _ledgerRepository.SaveAsync(ledger, context.CancellationToken);

        var serverMessage = new GroupStreamServerMessage
        {
            Broadcast = new GroupBroadcastEnvelope
            {
                ConversationId = request.ConversationId,
                Epoch = request.Epoch,
                SenderKeyIteration = request.SenderKeyIteration,
                Ciphertext = request.Ciphertext,
                AuthorSignature = request.AuthorSignature
            }
        };

        var activeTokensWithStreams = new HashSet<BlindedRoutingToken>();
        if (_subscribers.TryGetValue(channelId, out var subs))
        {
            foreach (var sub in subs.Values)
            {
                if (sub.Writer.TryWrite(serverMessage) && sub.RoutingToken.HasValue)
                {
                    activeTokensWithStreams.Add(sub.RoutingToken.Value);
                }
            }
        }

        // Transient fan-out: targets are supplied by the sender per dispatch, enqueued into
        // each target mailbox, and discarded. Nothing is persisted on the ledger — the blind
        // relay holds zero routing tables (session-flow §8.3, §9.3).
        foreach (var tokenBytes in request.TargetRoutingTokens)
        {
            if (tokenBytes.Length != 16)
            {
                continue;
            }

            var token = BlindedRoutingToken.FromBytes(tokenBytes.Span);
            if (activeTokensWithStreams.Contains(token))
            {
                continue;
            }

            var sealedEnvelope = new SealedEnvelopeProto
            {
                RecipientRoutingToken = ByteString.CopyFrom(token.ToByteArray()),
                DeliveryToken = ByteString.Empty,
                EncryptedPackage = request.Ciphertext,
                ExpiresAtUtc = Timestamp.FromDateTimeOffset(_timeProvider.UtcNow.AddDays(7))
            };

            var queued = new RelayQueuedEnvelopeRecord(
                MailboxQueueId.Parse(Guid.NewGuid().ToString("N")),
                sealedEnvelope.ToByteArray(),
                _timeProvider.UtcNow);

            await _mailboxStore.EnqueueEnvelopeAsync(token, queued, context.CancellationToken);
        }

        return new DispatchGroupMessageResponse { Accepted = true };
    }

    public override async Task SubscribeGroupStream(
        GroupStreamClientMessage request,
        IServerStreamWriter<GroupStreamServerMessage> responseStream,
        ServerCallContext context)
    {
        if (request.ConversationId.Length != 16)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Conversation ID must be 16 bytes."));
        }

        if (request.ZkPresentationProof.Length < 64)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "INVALID_ZK_PROOF"));
        }

        var channelId = ParseConversationId(request.ConversationId);
        var ledger = await _ledgerRepository.GetByChannelIdAsync(channelId, context.CancellationToken);
        if (ledger == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Group not found."));
        }

        var proof = ZkPresentationBytes.FromSpan(request.ZkPresentationProof.Span);
        var streamSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);
        var verifyResult = ledger.VerifyReadAccess(proof, streamSecretParams, _zkGroupVerifier, _timeProvider);
        if (verifyResult.IsFailure)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "INVALID_ZK_PROOF"));
        }

        var boundedChannel = Channel.CreateBounded<GroupStreamServerMessage>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        });

        var subId = Guid.NewGuid();
        BlindedRoutingToken? routingToken = null;
        if (request.SubscriberRoutingToken.Length == 16)
        {
            routingToken = BlindedRoutingToken.FromBytes(request.SubscriberRoutingToken.Span);
        }

        var channelSubs = _subscribers.GetOrAdd(channelId, _ => new ConcurrentDictionary<Guid, GroupSubscriber>());
        channelSubs[subId] = new GroupSubscriber(subId, routingToken, boundedChannel.Writer);

        try
        {
            while (await boundedChannel.Reader.WaitToReadAsync(context.CancellationToken))
            {
                while (boundedChannel.Reader.TryRead(out var msg))
                {
                    await responseStream.WriteAsync(msg);
                }
            }
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            // Client closed stream normally
        }
        finally
        {
            channelSubs.TryRemove(subId, out _);
        }
    }

    private static GroupLedgerMutationKind? MapMutationAction(GroupMutationAction action)
    {
        return action switch
        {
            GroupMutationAction.AddPendingMember => GroupLedgerMutationKind.AddPending,
            GroupMutationAction.PromotePendingMember => GroupLedgerMutationKind.PromotePending,
            GroupMutationAction.DeletePendingMember => GroupLedgerMutationKind.DeletePending,
            GroupMutationAction.DeleteMember => GroupLedgerMutationKind.DeleteMember,
            GroupMutationAction.ModifyTitle => GroupLedgerMutationKind.ModifyTitle,
            _ => null
        };
    }

    private async Task<byte[]> SignGroupChangeAsync(
        ChannelId channelId,
        EpochNumber newRevision,
        byte[] changeActions,
        CancellationToken cancellationToken)
    {
        var privateKey = await _identityKeyStore.GetIdentityPrivateKeyAsync(_relayIdentityId, cancellationToken);
        if (privateKey == null)
        {
            throw new RpcException(new Status(StatusCode.Internal, "Relay identity signing key is unavailable."));
        }

        try
        {
            // Signable payload: channelId(16) || new_revision(4, little-endian) || change_actions
            var payload = new byte[20 + changeActions.Length];
            channelId.TryWriteBytes(payload.AsSpan(0, 16));
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16, 4), newRevision.Value);
            changeActions.CopyTo(payload.AsSpan(20));

            return _cryptoEngine.SignEd25519(privateKey.Span, payload);
        }
        finally
        {
            privateKey.Zeroize();
        }
    }

    private void BroadcastMessage(ChannelId channelId, GroupStreamServerMessage message)
    {
        if (_subscribers.TryGetValue(channelId, out var subs))
        {
            foreach (var sub in subs.Values)
            {
                sub.Writer.TryWrite(message);
            }
        }
    }
}
