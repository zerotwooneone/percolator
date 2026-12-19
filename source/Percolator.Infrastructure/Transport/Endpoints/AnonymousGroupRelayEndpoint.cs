namespace Percolator.Infrastructure.Transport.Endpoints;

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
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
/// proof classes and return fresh <c>GroupSendEndorsementsResponse</c> bytes for MRM dispatch.
/// </summary>
public sealed class AnonymousGroupRelayEndpoint : AnonymousGroupRelayService.AnonymousGroupRelayServiceBase
{
    private readonly IRelayLedgerRepository _ledgerRepository;
    private readonly IZkGroupVerifier _zkGroupVerifier;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IRelayServerSecretParamsProvider _serverSecretParamsProvider;
    private readonly Domain.Identities.PublicIdentityId _relayIdentityId;

    private static readonly ConcurrentDictionary<ChannelId, SemaphoreSlim> MutationLocks = new();

    public AnonymousGroupRelayEndpoint(
        IRelayLedgerRepository ledgerRepository,
        IZkGroupVerifier zkGroupVerifier,
        ILocalIdentityKeyStore identityKeyStore,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        IRelayServerSecretParamsProvider serverSecretParamsProvider,
        Domain.Identities.PublicIdentityId? relayIdentityId = null)
    {
        _ledgerRepository = ledgerRepository ?? throw new ArgumentNullException(nameof(ledgerRepository));
        _zkGroupVerifier = zkGroupVerifier ?? throw new ArgumentNullException(nameof(zkGroupVerifier));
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

        var gseBytes = IssueEndorsements(ledger, serverSecretParams);

        return new CreateGroupResponse
        {
            Created = true,
            CurrentEpoch = ledger.CurrentEpoch.Value,
            GroupSendEndorsementsResponse = gseBytes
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

        var gseBytes = IssueEndorsements(ledger, serverSecretParams);

        return new FetchGroupStateResponse
        {
            CurrentEpoch = ledger.CurrentEpoch.Value,
            EncryptedRosterBlob = ByteString.CopyFrom(ledger.EncryptedRosterBlob.Span),
            ZkPublicParams = ByteString.CopyFrom(ledger.PublicParams.Span),
            GroupSendEndorsementsResponse = gseBytes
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

            var changeActions = request.ChangeActions.ToByteArray();
            var serverSignature = await SignGroupChangeAsync(channelId, ledger.CurrentEpoch, changeActions, context.CancellationToken);
            var gseBytes = IssueEndorsements(ledger, serverSecretParams);

            return new CommitRosterMutationResponse
            {
                Committed = true,
                NewRevision = ledger.CurrentEpoch.Value,
                ChangeActions = ByteString.CopyFrom(changeActions),
                ServerSignature = ByteString.CopyFrom(serverSignature),
                GroupSendEndorsementsResponse = gseBytes
            };
        }
        finally
        {
            mutationLock.Release();
        }
    }

    private ByteString IssueEndorsements(RelayGroupLedger ledger, ServerSecretParamsBytes serverSecretParams)
    {
        var members = ledger.ActiveUuidCiphertexts.ToList();
        if (members.Count == 0)
        {
            return ByteString.Empty;
        }

        var expiration = _zkGroupVerifier.GetDefaultGroupSendEndorsementExpiration(_timeProvider.UtcNow);
        var issued = _zkGroupVerifier.IssueGroupSendEndorsements(serverSecretParams, members, expiration);
        if (issued.IsFailure)
        {
            throw new RpcException(new Status(StatusCode.Internal, issued.Error!.Description));
        }

        return ByteString.CopyFrom(issued.Value!.Span);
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
            GroupMutationAction.ModifyTimer => GroupLedgerMutationKind.ModifyTimer,
            GroupMutationAction.ModifyRole => GroupLedgerMutationKind.ModifyRole,
            GroupMutationAction.ModifyMemberProfile => GroupLedgerMutationKind.ModifyMemberProfile,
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
}
