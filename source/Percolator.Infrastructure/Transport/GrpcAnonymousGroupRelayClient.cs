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
/// gRPC implementation of the anonymous group relay driven port. All operations are
/// unauthenticated: authorization is carried exclusively by ZK presentations. The client
/// never transmits plaintext member identities, titles, or routing tables — roster state
/// travels only inside the opaque encrypted blob (session-flow §6, §7).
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
            EncryptedGenesisBlob = ByteString.CopyFrom(request.InitialStateBlob.Span),
            ZkPublicParams = ByteString.CopyFrom(request.PublicParams.Span),
            ZkPresentationProof = ByteString.CopyFrom(request.AuthPresentation.Span)
        };
        AddRoleSets(request, grpcRequest.AdminUuidCiphertexts, grpcRequest.ActiveUuidCiphertexts, grpcRequest.PendingUuidCiphertexts);

        try
        {
            var client = CreateClient(request.RelayEndpoint);
            var response = await client.CreateGroupAsync(grpcRequest, cancellationToken: ct).ConfigureAwait(false);
            if (!response.Created)
            {
                return DomainResult<CreateGroupRelayResult>.Failure(
                    new DomainError("GROUP_CREATE_REJECTED", "Relay rejected group creation."));
            }

            var gse = response.GroupSendEndorsementsResponse.IsEmpty
                ? null
                : GroupSendEndorsementsResponseBytes.FromSpan(response.GroupSendEndorsementsResponse.Span);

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

        // The mutation kind is declared inside the change actions document; mapping it onto
        // the wire enum keeps the relay's proof-class enforcement aligned with what the
        // presenter actually signed.
        int mutationKind;
        try
        {
            mutationKind = Serialization.GroupWire.GroupChangeActions.Parser.ParseFrom(request.ChangeActions.Span).MutationKind;
        }
        catch (Exception ex)
        {
            return DomainResult<GroupChangeRelayResult>.Failure(
                new DomainError("ACTIONS_DECODE_FAILED", $"Failed to decode group change actions: {ex.Message}"));
        }

        var mutationAction = MapMutationKind((GroupLedgerMutationKind)mutationKind);
        if (mutationAction == null)
        {
            return DomainResult<GroupChangeRelayResult>.Failure(
                new DomainError("INVALID_MUTATION_KIND", $"Unknown mutation kind {mutationKind}."));
        }

        var grpcRequest = new CommitRosterMutationRequest
        {
            ConversationId = ByteString.CopyFrom(request.ChannelId.ToByteArray()),
            BaseEpoch = request.ExpectedRevision.Value,
            NewRosterBlob = ByteString.CopyFrom(request.NewStateBlob.Span),
            ZkPresentationProof = ByteString.CopyFrom(request.AuthPresentation.Span),
            MutationAction = mutationAction.Value,
            ChangeActions = ByteString.CopyFrom(request.ChangeActions.Span)
        };
        AddRoleSets(request, grpcRequest.AdminUuidCiphertexts, grpcRequest.ActiveUuidCiphertexts, grpcRequest.PendingUuidCiphertexts);

        try
        {
            var client = CreateClient(request.RelayEndpoint);
            var response = await client.CommitRosterMutationAsync(grpcRequest, cancellationToken: ct).ConfigureAwait(false);
            if (!response.Committed)
            {
                return DomainResult<GroupChangeRelayResult>.Failure(
                    new DomainError("GROUP_CHANGE_REJECTED", "Relay rejected the group change."));
            }

            // Assemble the server-signed GroupChange envelope fanned out to active members.
            var signedChange = new Serialization.GroupWire.GroupChange
            {
                Actions = response.ChangeActions,
                ServerSignature = response.ServerSignature
            };

            var gse = response.GroupSendEndorsementsResponse.IsEmpty
                ? null
                : GroupSendEndorsementsResponseBytes.FromSpan(response.GroupSendEndorsementsResponse.Span);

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
            var gse = response.GroupSendEndorsementsResponse.IsEmpty
                ? null
                : GroupSendEndorsementsResponseBytes.FromSpan(response.GroupSendEndorsementsResponse.Span);

            return DomainResult<GroupStateRelaySnapshot>.Success(new GroupStateRelaySnapshot(
                new EpochNumber(response.CurrentEpoch),
                ZkGroupPublicParams.FromSpan(response.ZkPublicParams.Span),
                EncryptedEntriesBlob.FromSpan(response.EncryptedRosterBlob.Span),
                gse));
        }
        catch (RpcException rpcEx)
        {
            return DomainResult<GroupStateRelaySnapshot>.Failure(MapRpcError(rpcEx));
        }
    }

    private static void AddRoleSets(
        CreateGroupRelayRequest request,
        Google.Protobuf.Collections.RepeatedField<ByteString> admin,
        Google.Protobuf.Collections.RepeatedField<ByteString> active,
        Google.Protobuf.Collections.RepeatedField<ByteString> pending)
    {
        admin.AddRange(request.AdminUuidCiphertexts.Select(c => ByteString.CopyFrom(c.Span)));
        active.AddRange(request.ActiveUuidCiphertexts.Select(c => ByteString.CopyFrom(c.Span)));
        pending.AddRange(request.PendingUuidCiphertexts.Select(c => ByteString.CopyFrom(c.Span)));
    }

    private static void AddRoleSets(
        ApplyGroupChangeRelayRequest request,
        Google.Protobuf.Collections.RepeatedField<ByteString> admin,
        Google.Protobuf.Collections.RepeatedField<ByteString> active,
        Google.Protobuf.Collections.RepeatedField<ByteString> pending)
    {
        admin.AddRange(request.AdminUuidCiphertexts.Select(c => ByteString.CopyFrom(c.Span)));
        active.AddRange(request.ActiveUuidCiphertexts.Select(c => ByteString.CopyFrom(c.Span)));
        pending.AddRange(request.PendingUuidCiphertexts.Select(c => ByteString.CopyFrom(c.Span)));
    }

    private static GroupMutationAction? MapMutationKind(GroupLedgerMutationKind kind)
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
            _ => null
        };
    }

    private static DomainError MapRpcError(RpcException rpcEx)
    {
        if (rpcEx.StatusCode == StatusCode.Aborted && rpcEx.Status.Detail.Contains("EPOCH_CONFLICT"))
        {
            return new DomainError("EPOCH_CONFLICT", "Relay epoch has moved on; rebase and retry.");
        }

        if (rpcEx.StatusCode == StatusCode.PermissionDenied)
        {
            return new DomainError("INVALID_ZK_PROOF", rpcEx.Status.Detail);
        }

        if (rpcEx.StatusCode == StatusCode.NotFound)
        {
            return new DomainError("GROUP_NOT_FOUND", rpcEx.Status.Detail);
        }

        return new DomainError("RELAY_ERROR", rpcEx.Status.Detail ?? rpcEx.Message);
    }
}
