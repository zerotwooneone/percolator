using Percolator.Infrastructure.Security;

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
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;

/// <summary>
/// Blind relay endpoint for Signal Groups V2 structured state.
/// </summary>
public sealed class AnonymousGroupRelayEndpoint : AnonymousGroupRelayService.AnonymousGroupRelayServiceBase
{
    private readonly IRelayLedgerRepository _ledgerRepository;
    private readonly IZkGroupVerifier _zkGroupVerifier;
    private readonly IGroupWireCodec _wireCodec;
    private readonly IRelaySigningKeyProvider _signingKeyProvider;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IRelayServerSecretParamsProvider _serverSecretParamsProvider;
    private readonly IRelayHostingPolicyProvider _policyProvider;
    private readonly Domain.Identities.PublicIdentityId _relayIdentityId;

    private const int MinEncryptedTitleBytes = 284;
    private const int MaxEncryptedTitleBytes = 2076;
    private const int ExactEncryptedTimerBytes = 33;
    private const int ExactEncryptedProfileBytes = 160;
    // GV2 group profile fields (avatar reference, description): 12-byte nonce +
    // 16-byte tag + ≥1-byte ciphertext lower bound; same upper bound as title.
    private const int MinEncryptedFieldBytes = 29;
    private const int MaxEncryptedFieldBytes = MaxEncryptedTitleBytes;
    private const int MaxGroupMembers = Domain.Channels.Model.GroupChannel.MaxGroupMembers;
    private const int MinZkProofBytes = 64;
    private const int MaxZkProofBytes = 4096;

    private sealed class RefCountedLock
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int RefCount;
    }

    private static readonly Dictionary<ChannelId, RefCountedLock> MutationLocks = new();
    private static readonly object MutationLocksSync = new();

    public AnonymousGroupRelayEndpoint(
        IRelayLedgerRepository ledgerRepository,
        IZkGroupVerifier zkGroupVerifier,
        IGroupWireCodec wireCodec,
        IRelaySigningKeyProvider signingKeyProvider,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        IRelayServerSecretParamsProvider serverSecretParamsProvider,
        IRelayHostingPolicyProvider policyProvider,
        Domain.Identities.PublicIdentityId relayIdentityId)
    {
        _ledgerRepository = ledgerRepository ?? throw new ArgumentNullException(nameof(ledgerRepository));
        _zkGroupVerifier = zkGroupVerifier ?? throw new ArgumentNullException(nameof(zkGroupVerifier));
        _wireCodec = wireCodec ?? throw new ArgumentNullException(nameof(wireCodec));
        _signingKeyProvider = signingKeyProvider ?? throw new ArgumentNullException(nameof(signingKeyProvider));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _serverSecretParamsProvider = serverSecretParamsProvider ?? throw new ArgumentNullException(nameof(serverSecretParamsProvider));
        _policyProvider = policyProvider ?? throw new ArgumentNullException(nameof(policyProvider));
        _relayIdentityId = relayIdentityId.IsValid
            ? relayIdentityId
            : throw new ArgumentException("Relay identity must be a valid PublicIdentityId — the hosting exchange must set it before endpoints are constructed.", nameof(relayIdentityId));
    }

    private static ChannelId ParseConversationId(ByteString conversationId) =>
        ChannelId.FromBytes(conversationId.Span);

    private void RequireGroupsEnabled()
    {
        if (!_policyProvider.GetPolicy().IsFeatureEnabled(RelayFeatureFlags.Groups))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Groups feature is disabled on this relay."));
        }
    }

    public override async Task<CreateGroupResponse> CreateGroup(CreateGroupRequest request, ServerCallContext context)
    {
        RequireGroupsEnabled();

        if (request.ConversationId.Length != 16)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Conversation ID must be 16 bytes."));
        }

        if (request.EncryptedTitle.IsEmpty || request.EncryptedDisappearingTimer.IsEmpty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted title and disappearing timer cannot be empty."));
        }

        if (request.ZkPublicParams.Length < 1 || request.ZkPublicParams.Length > 500)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "ZkPublicParams must be between 1 and 500 bytes."));
        }

        ValidateZkProof(request.ZkPresentationProof);

        if (request.EncryptedTitle.Length > MaxEncryptedTitleBytes)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Encrypted title exceeds maximum size."));
        }
        if (request.EncryptedTitle.Length < MinEncryptedTitleBytes)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted title is below minimum size."));
        }
        if (request.EncryptedDisappearingTimer.Length != ExactEncryptedTimerBytes)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted disappearing timer must be 33 bytes."));
        }
        if (request.HasCreatorEncryptedProfile && request.CreatorEncryptedProfile.Length != ExactEncryptedProfileBytes)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Creator encrypted profile must be absent or 160 bytes."));
        }
        if (request.HasEncryptedAvatar &&
            (request.EncryptedAvatar.Length < MinEncryptedFieldBytes || request.EncryptedAvatar.Length > MaxEncryptedFieldBytes))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted avatar is out of bounds."));
        }
        if (request.HasEncryptedDescription &&
            (request.EncryptedDescription.Length < MinEncryptedFieldBytes || request.EncryptedDescription.Length > MaxEncryptedFieldBytes))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted description is out of bounds."));
        }
        if (request.InitialPendingMembers.Count + 1 > MaxGroupMembers)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Group member count exceeds maximum."));
        }

        if (request.InitialPendingMembers.Any(p => p.UuidCiphertext.Length != 65))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Pending member ciphertexts must be 65 bytes."));
        }

        if (request.InitialPendingMembers.Any(p => p.Role is not ((int)ChannelRole.Member or (int)ChannelRole.Admin)))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Pending member roles must be valid ChannelRole values."));
        }

        var channelId = ParseConversationId(request.ConversationId);
        var encryptedTitle = EncryptedFieldBytes.FromSpan(request.EncryptedTitle.Span);
        var encryptedTimer = EncryptedFieldBytes.FromSpan(request.EncryptedDisappearingTimer.Span);
        var creatorProfile = request.HasCreatorEncryptedProfile && !request.CreatorEncryptedProfile.IsEmpty
            ? EncryptedFieldBytes.FromSpan(request.CreatorEncryptedProfile.Span)
            : null;
        var initialPending = request.InitialPendingMembers
            .Select(p => (UuidCiphertextBytes.FromSpan(p.UuidCiphertext.Span), (ChannelRole)p.Role))
            .ToArray();
        var publicParams = ZkGroupPublicParams.FromSpan(request.ZkPublicParams.Span);
        var creatorPresentation = ZkPresentationBytes.FromSpan(request.ZkPresentationProof.Span);
        var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);

        var createResult = RelayGroupLedger.CreateGenesis(
            channelId,
            _relayIdentityId,
            encryptedTitle,
            encryptedTimer,
            creatorProfile,
            initialPending,
            publicParams,
            creatorPresentation,
            serverSecretParams,
            _zkGroupVerifier,
            _timeProvider,
            request.HasEncryptedAvatar && !request.EncryptedAvatar.IsEmpty
                ? EncryptedFieldBytes.FromSpan(request.EncryptedAvatar.Span)
                : null,
            request.HasEncryptedDescription && !request.EncryptedDescription.IsEmpty
                ? EncryptedFieldBytes.FromSpan(request.EncryptedDescription.Span)
                : null);

        if (createResult.IsFailure)
        {
            var statusCode = createResult.Error!.Code is DomainErrorCodes.InvalidZkProof or DomainErrorCodes.CreatorCannotBePending
                ? StatusCode.PermissionDenied
                : StatusCode.InvalidArgument;
            throw new RpcException(new Status(statusCode, createResult.Error!.Description));
        }

        var ledger = createResult.Value!;
        var createSave = await _ledgerRepository.SaveAsync(ledger, context.CancellationToken);
        if (createSave.IsFailure)
        {
            var statusCode = createSave.Error!.Code == DomainErrorCodes.EpochConflict
                ? StatusCode.Aborted
                : StatusCode.Internal;
            throw new RpcException(new Status(statusCode, createSave.Error!.Code));
        }

        var gseBytes = IssueEndorsements(ledger, serverSecretParams);
        var response = new CreateGroupResponse
        {
            Created = true,
            CurrentEpoch = ledger.CurrentEpoch.Value
        };
        if (!gseBytes.IsEmpty)
        {
            response.GroupSendEndorsementsResponse = gseBytes;
        }

        return response;
    }

    public override async Task<FetchGroupStateResponse> FetchGroupState(FetchGroupStateRequest request, ServerCallContext context)
    {
        RequireGroupsEnabled();

        if (request.ConversationId.Length != 16)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Conversation ID must be 16 bytes."));
        }

        if (request.ZkPresentationProof.Length < 64)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, DomainErrorCodes.InvalidZkProof));
        }

        var channelId = ParseConversationId(request.ConversationId);
        var ledger = await _ledgerRepository.GetByChannelIdAsync(channelId, context.CancellationToken);
        if (ledger == null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Group not found."));
        }

        ValidateZkProof(request.ZkPresentationProof);
        var proof = ZkPresentationBytes.FromSpan(request.ZkPresentationProof.Span);
        var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);
        var verifyResult = ledger.VerifyReadAccess(proof, serverSecretParams, _zkGroupVerifier, _timeProvider);
        if (verifyResult.IsFailure)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, DomainErrorCodes.InvalidZkProof));
        }

        var gseBytes = IssueEndorsements(ledger, serverSecretParams);
        var response = new FetchGroupStateResponse
        {
            CurrentEpoch = ledger.CurrentEpoch.Value,
            ZkPublicParams = ByteString.CopyFrom(ledger.PublicParams.Span),
            EncryptedTitle = ByteString.CopyFrom(ledger.EncryptedTitle.Span),
            EncryptedDisappearingTimer = ByteString.CopyFrom(ledger.EncryptedDisappearingTimer.Span)
        };
        if (!gseBytes.IsEmpty)
        {
            response.GroupSendEndorsementsResponse = gseBytes;
        }
        if (ledger.EncryptedAvatar is not null)
        {
            response.EncryptedAvatar = ByteString.CopyFrom(ledger.EncryptedAvatar.Span);
        }
        if (ledger.EncryptedDescription is not null)
        {
            response.EncryptedDescription = ByteString.CopyFrom(ledger.EncryptedDescription.Span);
        }

        foreach (var member in ledger.ActiveMembers.Values)
        {
            var memberProto = new ActiveMemberProto
            {
                UuidCiphertext = ByteString.CopyFrom(member.UuidCiphertext.Span),
                Role = (int)member.Role,
                JoinedAtEpoch = member.JoinedAtEpoch.Value,
                JoinedAtUnixMs = member.JoinedAtUtc.ToUnixTimeMilliseconds()
            };
            if (member.EncryptedProfileCredential is not null)
            {
                memberProto.EncryptedProfileCredential = ByteString.CopyFrom(member.EncryptedProfileCredential.Span);
            }

            response.ActiveMembers.Add(memberProto);
        }

        foreach (var pending in ledger.PendingMembers.Values)
        {
            response.PendingMembers.Add(new PendingMemberProto
            {
                UuidCiphertext = ByteString.CopyFrom(pending.UuidCiphertext.Span),
                Role = (int)pending.Role,
                AddedByUuidCiphertext = ByteString.CopyFrom(pending.AddedByCiphertext.Span),
                InvitedAtUnixMs = pending.InvitedAtUtc.ToUnixTimeMilliseconds()
            });
        }

        return response;
    }

    public override async Task<CommitRosterMutationResponse> CommitRosterMutation(CommitRosterMutationRequest request, ServerCallContext context)
    {
        RequireGroupsEnabled();

        if (request.ConversationId.Length != 16)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Conversation ID must be 16 bytes."));
        }

        ValidateZkProof(request.ZkPresentationProof);
        ValidateMutationPayloadBounds(request);

        var delta = TranslateDelta(request);
        var channelId = ParseConversationId(request.ConversationId);
        var mutationLock = await AcquireMutationLockAsync(channelId, context.CancellationToken);
        try
        {
            var ledger = await _ledgerRepository.GetByChannelIdAsync(channelId, context.CancellationToken);
            if (ledger == null)
            {
                throw new RpcException(new Status(StatusCode.NotFound, "Group not found."));
            }

            ValidateZkProof(request.ZkPresentationProof);
        var proof = ZkPresentationBytes.FromSpan(request.ZkPresentationProof.Span);
            var baseEpoch = new EpochNumber(request.BaseEpoch);
            var serverSecretParams = await _serverSecretParamsProvider.GetOrCreateAsync(_relayIdentityId, context.CancellationToken);

            var result = ledger.CommitMutation(
                baseEpoch,
                delta,
                proof,
                serverSecretParams,
                _zkGroupVerifier,
                _timeProvider);
            if (result.IsFailure)
            {
                if (result.Error!.Code == DomainErrorCodes.EpochConflict)
                {
                    throw new RpcException(new Status(StatusCode.Aborted, DomainErrorCodes.EpochConflict));
                }
                if (result.Error.Code is DomainErrorCodes.InvalidZkProof or DomainErrorCodes.UnauthorizedMutation)
                {
                    throw new RpcException(new Status(StatusCode.PermissionDenied, result.Error.Code));
                }
                throw new RpcException(new Status(StatusCode.InvalidArgument, result.Error.Description));
            }

            var saveResult = await _ledgerRepository.SaveAsync(ledger, context.CancellationToken);
            if (saveResult.IsFailure)
            {
                // Persistence CAS — the relay head moved past the committed epoch
                // between CommitMutation and SaveAsync (cross-instance race).
                var statusCode = saveResult.Error!.Code == DomainErrorCodes.EpochConflict
                    ? StatusCode.Aborted
                    : StatusCode.Internal;
                throw new RpcException(new Status(statusCode, saveResult.Error!.Code));
            }

            var applied = result.Value!;
            var changeActions = _wireCodec.SerializeChangeActions(applied).Span.ToArray();
            var serverSignature = await SignGroupChangeAsync(channelId, applied.NewEpoch, changeActions, context.CancellationToken);
            var gseBytes = IssueEndorsements(ledger, serverSecretParams);

            var response = new CommitRosterMutationResponse
            {
                Committed = true,
                NewRevision = applied.NewEpoch.Value,
                ChangeActions = ByteString.CopyFrom(changeActions),
                ServerSignature = ByteString.CopyFrom(serverSignature)
            };
            if (!gseBytes.IsEmpty)
            {
                response.GroupSendEndorsementsResponse = gseBytes;
            }

            return response;
        }
        finally
        {
            ReleaseMutationLock(channelId, mutationLock);
        }
    }

    private static void ValidateZkProof(ByteString zkPresentationProof)
    {
        if (zkPresentationProof.Length < MinZkProofBytes || zkPresentationProof.Length > MaxZkProofBytes)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, DomainErrorCodes.InvalidZkProof));
        }
    }

    private static void ValidateMutationPayloadBounds(CommitRosterMutationRequest request)
    {
        switch (request.MutationAction)
        {
            case GroupMutationAction.ModifyTitle:
                if (request.EncryptedField.Length > MaxEncryptedTitleBytes)
                {
                    throw new RpcException(new Status(StatusCode.ResourceExhausted, "Encrypted title exceeds maximum size."));
                }
                if (request.EncryptedField.Length < MinEncryptedTitleBytes)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted title is below minimum size."));
                }
                break;

            case GroupMutationAction.ModifyTimer:
                if (request.EncryptedField.Length != ExactEncryptedTimerBytes)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted disappearing timer must be 33 bytes."));
                }
                break;

            case GroupMutationAction.PromotePendingMember:
            case GroupMutationAction.ModifyMemberProfile:
                if (request.HasEncryptedField && !request.EncryptedField.IsEmpty && request.EncryptedField.Length != ExactEncryptedProfileBytes)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted profile must be absent or 160 bytes."));
                }
                break;

            case GroupMutationAction.ModifyAvatar:
            case GroupMutationAction.ModifyDescription:
                if (request.HasEncryptedField && !request.EncryptedField.IsEmpty &&
                    (request.EncryptedField.Length < MinEncryptedFieldBytes || request.EncryptedField.Length > MaxEncryptedFieldBytes))
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted group profile field is out of bounds."));
                }
                break;
        }
    }

    private static async Task<RefCountedLock> AcquireMutationLockAsync(ChannelId channelId, CancellationToken ct)
    {
        RefCountedLock entry;
        lock (MutationLocksSync)
        {
            if (!MutationLocks.TryGetValue(channelId, out entry!))
            {
                entry = new RefCountedLock();
                MutationLocks[channelId] = entry;
            }
            entry.RefCount++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(ct).ConfigureAwait(false);
            return entry;
        }
        catch
        {
            lock (MutationLocksSync)
            {
                if (--entry.RefCount == 0 && MutationLocks.TryGetValue(channelId, out var current) && ReferenceEquals(current, entry))
                {
                    MutationLocks.Remove(channelId);
                }
            }
            throw;
        }
    }

    private static void ReleaseMutationLock(ChannelId channelId, RefCountedLock entry)
    {
        entry.Semaphore.Release();
        lock (MutationLocksSync)
        {
            if (--entry.RefCount == 0 && MutationLocks.TryGetValue(channelId, out var current) && ReferenceEquals(current, entry))
            {
                MutationLocks.Remove(channelId);
            }
        }
    }

    private static RelayMutationDelta TranslateDelta(CommitRosterMutationRequest request)
    {
        switch (request.MutationAction)
        {
            case GroupMutationAction.AddPendingMember:
                RequireTarget(request);
                RequireRole(request);
                RejectField(request);
                return new RelayMutationDelta.AddPending(
                    UuidCiphertextBytes.FromSpan(request.TargetUuidCiphertext.Span),
                    (ChannelRole)request.Role);

            case GroupMutationAction.PromotePendingMember:
                RejectTarget(request);
                RejectRole(request);
                return new RelayMutationDelta.PromotePending(
                    request.HasEncryptedField && !request.EncryptedField.IsEmpty
                        ? EncryptedFieldBytes.FromSpan(request.EncryptedField.Span)
                        : null);

            case GroupMutationAction.DeletePendingMember:
                RequireTarget(request);
                RejectRole(request);
                RejectField(request);
                return new RelayMutationDelta.DeletePending(
                    UuidCiphertextBytes.FromSpan(request.TargetUuidCiphertext.Span));

            case GroupMutationAction.DeleteMember:
                RequireTarget(request);
                RejectRole(request);
                RejectField(request);
                return new RelayMutationDelta.DeleteMember(
                    UuidCiphertextBytes.FromSpan(request.TargetUuidCiphertext.Span));

            case GroupMutationAction.ModifyRole:
                RequireTarget(request);
                RequireRole(request);
                RejectField(request);
                return new RelayMutationDelta.ModifyRole(
                    UuidCiphertextBytes.FromSpan(request.TargetUuidCiphertext.Span),
                    (ChannelRole)request.Role);

            case GroupMutationAction.ModifyTitle:
                RejectTarget(request);
                RejectRole(request);
                RequireField(request);
                return new RelayMutationDelta.SetTitle(
                    EncryptedFieldBytes.FromSpan(request.EncryptedField.Span));

            case GroupMutationAction.ModifyTimer:
                RejectTarget(request);
                RejectRole(request);
                RequireField(request);
                return new RelayMutationDelta.SetDisappearingTimer(
                    EncryptedFieldBytes.FromSpan(request.EncryptedField.Span));

            case GroupMutationAction.ModifyMemberProfile:
                RejectTarget(request);
                RejectRole(request);
                return new RelayMutationDelta.SetOwnProfileCredential(
                    request.HasEncryptedField && !request.EncryptedField.IsEmpty
                        ? EncryptedFieldBytes.FromSpan(request.EncryptedField.Span)
                        : null);

            case GroupMutationAction.ModifyAvatar:
                RejectTarget(request);
                RejectRole(request);
                return new RelayMutationDelta.SetAvatar(
                    request.HasEncryptedField && !request.EncryptedField.IsEmpty
                        ? EncryptedFieldBytes.FromSpan(request.EncryptedField.Span)
                        : null);

            case GroupMutationAction.ModifyDescription:
                RejectTarget(request);
                RejectRole(request);
                return new RelayMutationDelta.SetDescription(
                    request.HasEncryptedField && !request.EncryptedField.IsEmpty
                        ? EncryptedFieldBytes.FromSpan(request.EncryptedField.Span)
                        : null);

            default:
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown or unspecified mutation action."));
        }
    }

    private static void RequireTarget(CommitRosterMutationRequest request)
    {
        if (!request.HasTargetUuidCiphertext || request.TargetUuidCiphertext.Length != 65)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Target UUID ciphertext must be present and 65 bytes."));
        }
    }

    private static void RejectTarget(CommitRosterMutationRequest request)
    {
        if (request.HasTargetUuidCiphertext)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Target UUID ciphertext is not valid for this mutation action."));
        }
    }

    private static void RequireField(CommitRosterMutationRequest request)
    {
        if (!request.HasEncryptedField || request.EncryptedField.IsEmpty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted field payload cannot be empty."));
        }
    }

    private static void RejectField(CommitRosterMutationRequest request)
    {
        if (request.HasEncryptedField)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Encrypted field payload is not valid for this mutation action."));
        }
    }

    private static void RequireRole(CommitRosterMutationRequest request)
    {
        if (!request.HasRole || request.Role is not ((int)ChannelRole.Member or (int)ChannelRole.Admin))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "role must be present and a valid ChannelRole for this mutation action."));
        }
    }

    private static void RejectRole(CommitRosterMutationRequest request)
    {
        if (request.HasRole)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "role is not valid for this mutation action."));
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
            throw new RpcException(new Status(StatusCode.Internal, issued.Error!.Code));
        }

        return ByteString.CopyFrom(issued.Value!.Span);
    }

    private async Task<byte[]> SignGroupChangeAsync(
        ChannelId channelId,
        EpochNumber newRevision,
        byte[] changeActions,
        CancellationToken cancellationToken)
    {
        var privateKey = await _signingKeyProvider.GetSigningPrivateKeyAsync(_relayIdentityId, cancellationToken);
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
