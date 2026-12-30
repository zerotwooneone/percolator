namespace Percolator.Infrastructure.Transport;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;

/// <summary>
/// gRPC implementation of the anonymous group relay driven port.
/// </summary>
public sealed class GrpcAnonymousGroupRelayClient : IAnonymousGroupRelayClient
{
    private readonly IPeerGrpcChannelFactory _channelFactory;

    public GrpcAnonymousGroupRelayClient(IPeerGrpcChannelFactory channelFactory)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
    }

    private AnonymousGroupRelayService.AnonymousGroupRelayServiceClient CreateClient(RelayEndpoint endpoint)
    {
        var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Unauthenticated);
        return new AnonymousGroupRelayService.AnonymousGroupRelayServiceClient(channel);
    }

    public async Task<DomainResult<CreateGroupRelayResult>> CreateGroupAsync(CreateGroupRelayRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var grpcRequest = new CreateGroupRequest
        {
            ConversationId = ByteString.CopyFrom(request.ChannelId.ToByteArray()),
            ZkPublicParams = ByteString.CopyFrom(request.PublicParams.Span),
            ZkPresentationProof = ByteString.CopyFrom(request.AuthPresentation.Span),
            EncryptedTitle = ByteString.CopyFrom(request.EncryptedTitle.Span),
            EncryptedDisappearingTimer = ByteString.CopyFrom(request.EncryptedDisappearingTimer.Span)
        };
        if (request.CreatorEncryptedProfile is not null)
        {
            grpcRequest.CreatorEncryptedProfile = ByteString.CopyFrom(request.CreatorEncryptedProfile.Span);
        }
        if (request.EncryptedAvatar is not null)
        {
            grpcRequest.EncryptedAvatar = ByteString.CopyFrom(request.EncryptedAvatar.Span);
        }
        if (request.EncryptedDescription is not null)
        {
            grpcRequest.EncryptedDescription = ByteString.CopyFrom(request.EncryptedDescription.Span);
        }

        foreach (var (inviteeCiphertext, role) in request.InitialPendingMembers)
        {
            grpcRequest.InitialPendingMembers.Add(new GenesisPendingMemberProto
            {
                UuidCiphertext = ByteString.CopyFrom(inviteeCiphertext.Span),
                Role = (int)role
            });
        }

        try
        {
            var client = CreateClient(request.RelayEndpoint);
            var response = await client.CreateGroupAsync(grpcRequest, cancellationToken: ct).ConfigureAwait(false);
            if (!response.Created)
            {
                return DomainResult<CreateGroupRelayResult>.Failure(
                    new DomainError("GROUP_CREATE_REJECTED", "Relay rejected group creation."));
            }

            var gse = response.HasGroupSendEndorsementsResponse
                ? GroupSendEndorsementsResponseBytes.FromSpan(response.GroupSendEndorsementsResponse.Span)
                : null;

            return DomainResult<CreateGroupRelayResult>.Success(new CreateGroupRelayResult(
                new EpochNumber(response.CurrentEpoch),
                gse));
        }
        catch (RpcException rpcEx)
        {
            return DomainResult<CreateGroupRelayResult>.Failure(MapRpcError(rpcEx));
        }
    }

    public async Task<DomainResult<GroupChangeRelayResult>> ApplyGroupChangeAsync(ApplyGroupChangeRelayRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var grpcRequest = new CommitRosterMutationRequest
        {
            ConversationId = ByteString.CopyFrom(request.ChannelId.ToByteArray()),
            BaseEpoch = request.ExpectedRevision.Value,
            ZkPresentationProof = ByteString.CopyFrom(request.AuthPresentation.Span),
            MutationAction = MapMutationKind(request.Delta.Kind)
        };

        switch (request.Delta)
        {
            case RelayMutationDelta.AddPending addPending:
                grpcRequest.TargetUuidCiphertext = ByteString.CopyFrom(addPending.TargetCiphertext.Span);
                grpcRequest.Role = (int)addPending.Role;
                break;
            case RelayMutationDelta.PromotePending promotePending:
                if (promotePending.EncryptedProfileCredential is not null)
                {
                    grpcRequest.EncryptedField = ByteString.CopyFrom(promotePending.EncryptedProfileCredential.Span);
                }
                break;
            case RelayMutationDelta.DeletePending deletePending:
                grpcRequest.TargetUuidCiphertext = ByteString.CopyFrom(deletePending.TargetCiphertext.Span);
                break;
            case RelayMutationDelta.DeleteMember deleteMember:
                grpcRequest.TargetUuidCiphertext = ByteString.CopyFrom(deleteMember.TargetCiphertext.Span);
                break;
            case RelayMutationDelta.ModifyRole modifyRole:
                grpcRequest.TargetUuidCiphertext = ByteString.CopyFrom(modifyRole.TargetCiphertext.Span);
                grpcRequest.Role = (int)modifyRole.NewRole;
                break;
            case RelayMutationDelta.SetTitle setTitle:
                grpcRequest.EncryptedField = ByteString.CopyFrom(setTitle.EncryptedTitle.Span);
                break;
            case RelayMutationDelta.SetDisappearingTimer setTimer:
                grpcRequest.EncryptedField = ByteString.CopyFrom(setTimer.EncryptedDisappearingTimer.Span);
                break;
            case RelayMutationDelta.SetOwnProfileCredential setProfile:
                if (setProfile.EncryptedProfileCredential is not null)
                {
                    grpcRequest.EncryptedField = ByteString.CopyFrom(setProfile.EncryptedProfileCredential.Span);
                }
                break;
            case RelayMutationDelta.SetAvatar setAvatar:
                if (setAvatar.EncryptedAvatar is not null)
                {
                    grpcRequest.EncryptedField = ByteString.CopyFrom(setAvatar.EncryptedAvatar.Span);
                }
                break;
            case RelayMutationDelta.SetDescription setDescription:
                if (setDescription.EncryptedDescription is not null)
                {
                    grpcRequest.EncryptedField = ByteString.CopyFrom(setDescription.EncryptedDescription.Span);
                }
                break;
        }

        try
        {
            var client = CreateClient(request.RelayEndpoint);
            var response = await client.CommitRosterMutationAsync(grpcRequest, cancellationToken: ct).ConfigureAwait(false);
            if (!response.Committed)
            {
                return DomainResult<GroupChangeRelayResult>.Failure(
                    new DomainError("GROUP_CHANGE_REJECTED", "Relay rejected the group change."));
            }

            if (!response.HasChangeActions || response.ChangeActions.IsEmpty ||
                !response.HasServerSignature || response.ServerSignature.Length != 64)
            {
                return DomainResult<GroupChangeRelayResult>.Failure(
                    new DomainError("GROUP_CHANGE_MALFORMED", "Committed group change is missing required actions or server signature."));
            }

            var signedChange = new Serialization.GroupWire.GroupChange
            {
                Actions = response.ChangeActions,
                ServerSignature = response.ServerSignature
            };

            var gse = response.HasGroupSendEndorsementsResponse
                ? GroupSendEndorsementsResponseBytes.FromSpan(response.GroupSendEndorsementsResponse.Span)
                : null;

            return DomainResult<GroupChangeRelayResult>.Success(new GroupChangeRelayResult(
                new EpochNumber(response.NewRevision),
                SignedGroupChangeBytes.FromSpan(signedChange.ToByteArray()),
                gse));
        }
        catch (RpcException rpcEx)
        {
            return DomainResult<GroupChangeRelayResult>.Failure(MapRpcError(rpcEx));
        }
    }

    public async Task<DomainResult<GroupStateRelaySnapshot>> FetchGroupStateAsync(
        ChannelId channelId,
        RelayEndpoint relayEndpoint,
        ZkPresentationBytes authPresentation,
        CancellationToken ct)
    {
        var grpcRequest = new FetchGroupStateRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            ZkPresentationProof = ByteString.CopyFrom(authPresentation.Span)
        };

        try
        {
            var client = CreateClient(relayEndpoint);
            var response = await client.FetchGroupStateAsync(grpcRequest, cancellationToken: ct).ConfigureAwait(false);
            if (response.ZkPublicParams.IsEmpty || response.EncryptedTitle.IsEmpty || response.EncryptedDisappearingTimer.IsEmpty)
            {
                return DomainResult<GroupStateRelaySnapshot>.Failure(
                    new DomainError("GROUP_STATE_MALFORMED", "Group state response is missing required fields."));
            }

            var gse = response.HasGroupSendEndorsementsResponse
                ? GroupSendEndorsementsResponseBytes.FromSpan(response.GroupSendEndorsementsResponse.Span)
                : null;

            var active = response.ActiveMembers
                .Select(m => new RelayMemberEntry(
                    UuidCiphertextBytes.FromSpan(m.UuidCiphertext.Span),
                    (ChannelRole)m.Role,
                    new EpochNumber(m.JoinedAtEpoch),
                    DateTimeOffset.FromUnixTimeMilliseconds(m.JoinedAtUnixMs),
                    m.HasEncryptedProfileCredential
                        ? EncryptedFieldBytes.FromSpan(m.EncryptedProfileCredential.Span)
                        : null))
                .ToArray();

            var pending = response.PendingMembers
                .Select(p => new RelayPendingMemberEntry(
                    UuidCiphertextBytes.FromSpan(p.UuidCiphertext.Span),
                    (ChannelRole)p.Role,
                    UuidCiphertextBytes.FromSpan(p.AddedByUuidCiphertext.Span),
                    DateTimeOffset.FromUnixTimeMilliseconds(p.InvitedAtUnixMs)))
                .ToArray();

            return DomainResult<GroupStateRelaySnapshot>.Success(new GroupStateRelaySnapshot(
                new EpochNumber(response.CurrentEpoch),
                ZkGroupPublicParams.FromSpan(response.ZkPublicParams.Span),
                EncryptedFieldBytes.FromSpan(response.EncryptedTitle.Span),
                EncryptedFieldBytes.FromSpan(response.EncryptedDisappearingTimer.Span),
                active,
                pending,
                gse,
                response.HasEncryptedAvatar && !response.EncryptedAvatar.IsEmpty
                    ? EncryptedFieldBytes.FromSpan(response.EncryptedAvatar.Span)
                    : null,
                response.HasEncryptedDescription && !response.EncryptedDescription.IsEmpty
                    ? EncryptedFieldBytes.FromSpan(response.EncryptedDescription.Span)
                    : null));
        }
        catch (RpcException rpcEx)
        {
            return DomainResult<GroupStateRelaySnapshot>.Failure(MapRpcError(rpcEx));
        }
    }

    private static GroupMutationAction MapMutationKind(GroupLedgerMutationKind kind)
    {
        return kind switch
        {
            GroupLedgerMutationKind.AddPending => GroupMutationAction.AddPendingMember,
            GroupLedgerMutationKind.PromotePending => GroupMutationAction.PromotePendingMember,
            GroupLedgerMutationKind.DeletePending => GroupMutationAction.DeletePendingMember,
            GroupLedgerMutationKind.DeleteMember => GroupMutationAction.DeleteMember,
            GroupLedgerMutationKind.ModifyTitle => GroupMutationAction.ModifyTitle,
            GroupLedgerMutationKind.ModifyTimer => GroupMutationAction.ModifyTimer,
            GroupLedgerMutationKind.ModifyRole => GroupMutationAction.ModifyRole,
            GroupLedgerMutationKind.ModifyMemberProfile => GroupMutationAction.ModifyMemberProfile,
            GroupLedgerMutationKind.ModifyAvatar => GroupMutationAction.ModifyAvatar,
            GroupLedgerMutationKind.ModifyDescription => GroupMutationAction.ModifyDescription,
            _ => GroupMutationAction.Unspecified
        };
    }

    private static DomainError MapRpcError(RpcException ex)
    {
        return ex.StatusCode switch
        {
            StatusCode.Aborted => new DomainError("EPOCH_CONFLICT", ex.Status.Detail),
            StatusCode.PermissionDenied => new DomainError(DomainErrorCodes.InvalidZkProof, ex.Status.Detail),
            StatusCode.NotFound => new DomainError("GROUP_NOT_FOUND", ex.Status.Detail),
            StatusCode.InvalidArgument => new DomainError("INVALID_ARGUMENT", ex.Status.Detail),
            _ => new DomainError("RELAY_RPC_ERROR", $"{ex.StatusCode}: {ex.Status.Detail}")
        };
    }
}
