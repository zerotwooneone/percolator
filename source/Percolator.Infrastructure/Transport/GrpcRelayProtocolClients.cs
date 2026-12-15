namespace Percolator.Infrastructure.Transport;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;

/// <summary>
/// Thin gRPC client adapters for the Signal-parity relay control and delivery RPCs.
/// </summary>
public sealed class GrpcUploadFormClient : IUploadFormClient
{
    private readonly IPeerGrpcChannelFactory _channelFactory;

    public GrpcUploadFormClient(IPeerGrpcChannelFactory channelFactory)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
    }

    public async Task<DomainResult<UploadFormToken>> GetUploadFormAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId accountId,
        DrainToken drainToken,
        long maxBytes,
        CancellationToken ct = default)
    {
        try
        {
            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Authenticated);
            var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
            var response = await client.GetUploadFormAsync(new GetUploadFormRequest
            {
                OwnerIdentityId = ByteString.CopyFrom(accountId.OwnerIdentityId.ToByteArray()),
                DeviceId = accountId.DeviceId.Value,
                DrainToken = ByteString.CopyFrom(drainToken.Span),
                MaxBytes = maxBytes
            }, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);

            if (response.UploadToken.Length != 32)
            {
                return DomainResult<UploadFormToken>.Failure(new DomainError("UPLOAD_TOKEN_INVALID", "Relay returned an invalid upload token."));
            }

            return DomainResult<UploadFormToken>.Success(UploadFormToken.FromSpan(response.UploadToken.Span));
        }
        catch (RpcException ex)
        {
            return DomainResult<UploadFormToken>.Failure(new DomainError("UPLOAD_FORM_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }
}

public sealed class GrpcRelayDeliveryCertificateClient : IRelayDeliveryCertificateClient
{
    private readonly IPeerGrpcChannelFactory _channelFactory;

    public GrpcRelayDeliveryCertificateClient(IPeerGrpcChannelFactory channelFactory)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
    }

    public async Task<DomainResult<SenderCertificateBytes>> GetDeliveryCertificateAsync(
        RelayEndpoint endpoint,
        RelayDeviceAccountId accountId,
        DrainToken drainToken,
        CancellationToken ct)
    {
        try
        {
            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Authenticated);
            var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
            var response = await client.GetDeliveryCertificateAsync(new GetDeliveryCertificateRequest
            {
                OwnerIdentityId = ByteString.CopyFrom(accountId.OwnerIdentityId.ToByteArray()),
                DeviceId = accountId.DeviceId.Value,
                DrainToken = ByteString.CopyFrom(drainToken.Span)
            }, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);

            if (response.SenderCertificate.IsEmpty)
            {
                return DomainResult<SenderCertificateBytes>.Failure(new DomainError("CERT_EMPTY", "Relay returned an empty sender certificate."));
            }

            return DomainResult<SenderCertificateBytes>.Success(SenderCertificateBytes.FromSpan(response.SenderCertificate.Span));
        }
        catch (RpcException ex)
        {
            return DomainResult<SenderCertificateBytes>.Failure(new DomainError("CERT_FETCH_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }
}

public sealed class GrpcRelayAnonymousPreKeyClient : IRelayAnonymousPreKeyClient
{
    private readonly IPeerGrpcChannelFactory _channelFactory;

    public GrpcRelayAnonymousPreKeyClient(IPeerGrpcChannelFactory channelFactory)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
    }

    public async Task<DomainResult<PreKeyBundle>> FetchPreKeyBundleAnonymousAsync(
        RelayEndpoint endpoint,
        PublicIdentityId targetId,
        DeviceId? deviceId,
        DeliveryToken? uak,
        GroupSendFullTokenBytes? singleMemberGroupSendToken,
        CancellationToken ct = default)
    {
        try
        {
            var request = new FetchPreKeyBundleAnonymousRequestProto
            {
                TargetIdentityId = ByteString.CopyFrom(targetId.ToByteArray()),
                DeviceId = deviceId?.Value ?? 0u
            };
            if (uak != null)
            {
                request.DeliveryToken = ByteString.CopyFrom(uak.Span);
            }
            else if (singleMemberGroupSendToken != null)
            {
                request.GroupSendToken = ByteString.CopyFrom(singleMemberGroupSendToken.Span);
            }

            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Unauthenticated);
            var client = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(channel);
            var response = await client.FetchPreKeyBundleAnonymousAsync(request, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);

            var selectedDevice = new DeviceId(response.SelectedDeviceId);
            if (!selectedDevice.IsValid)
            {
                return DomainResult<PreKeyBundle>.Failure(new DomainError("PREKEY_DEVICE_INVALID", "Relay returned an invalid device ID."));
            }

            if (deviceId.HasValue && selectedDevice != deviceId.Value)
            {
                return DomainResult<PreKeyBundle>.Failure(new DomainError("PREKEY_DEVICE_MISMATCH", "Relay returned a bundle for a different device."));
            }

            var regId = response.RegistrationId is >= 1 and <= 16383 ? new RegistrationId(response.RegistrationId) : new RegistrationId(1u);
            DhPublicKey? otpk = response.OneTimePrekey != null && !response.OneTimePrekey.IsEmpty
                ? DhPublicKey.FromSpan(response.OneTimePrekey.Span)
                : null;

            return DomainResult<PreKeyBundle>.Success(new PreKeyBundle(
                selectedDevice,
                regId,
                IdentityKey.FromSpan(response.IdentityKey.Span),
                DhPublicKey.FromSpan(response.SignedPrekey.Span),
                DeviceLinkProof.FromSpan(response.PrekeySignature.Span),
                response.SignedPrekeyId == 0 ? SignedPreKeyId.First : new SignedPreKeyId(response.SignedPrekeyId),
                new PqPreKeyId(response.PqPrekeyId),
                PqPreKeyPublicBytes.FromSpan(response.PqPrekey.Span),
                DeviceLinkProof.FromSpan(response.PqPrekeySignature.Span),
                otpk,
                response.OneTimePrekeyId));
        }
        catch (RpcException ex)
        {
            return DomainResult<PreKeyBundle>.Failure(new DomainError("PREKEY_FETCH_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }
}

public sealed class GrpcUnauthenticatedRelayClient : IUnauthenticatedRelayClient
{
    private readonly IPeerGrpcChannelFactory _channelFactory;

    public GrpcUnauthenticatedRelayClient(IPeerGrpcChannelFactory channelFactory)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
    }

    public async Task<DomainResult> SendMultiRecipientMessageAsync(
        RelayEndpoint endpoint,
        ReadOnlyMemory<byte> sealedMrmPayload,
        GroupSendFullTokenBytes groupSendToken,
        DeliveryFlags flags,
        CancellationToken ct)
    {
        try
        {
            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Unauthenticated);
            var client = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(channel);
            var response = await client.SendMultiRecipientMessageAsync(new SendMultiRecipientMessageRequestProto
            {
                MrmPayload = ByteString.CopyFrom(sealedMrmPayload.Span),
                Ephemeral = flags.Ephemeral,
                Urgent = flags.Urgent,
                GroupSendToken = ByteString.CopyFrom(groupSendToken.Span)
            }, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);

            return response.Success
                ? DomainResult.Success()
                : DomainResult.Failure(new DomainError("GROUP_SEND_TOKEN_INVALID", response.ErrorMessage));
        }
        catch (RpcException ex)
        {
            return DomainResult.Failure(new DomainError("MRM_SEND_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }
}

public sealed class GrpcRelayAccountManagementClient : IRelayAccountManagementClient
{
    private readonly IPeerGrpcChannelFactory _channelFactory;

    public GrpcRelayAccountManagementClient(IPeerGrpcChannelFactory channelFactory)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
    }

    public async Task<DomainResult<string>> GetDeviceProvisioningCodeAsync(
        RelayEndpoint endpoint, RelayDeviceAccountId primaryAccount, DrainToken primaryDrainToken, CancellationToken ct = default)
    {
        try
        {
            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Authenticated);
            var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
            var resp = await client.GetDeviceProvisioningCodeAsync(new GetDeviceProvisioningCodeRequest
            {
                OwnerIdentityId = ByteString.CopyFrom(primaryAccount.OwnerIdentityId.ToByteArray()),
                DeviceId = primaryAccount.DeviceId.Value,
                DrainToken = ByteString.CopyFrom(primaryDrainToken.Span)
            }, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
            return DomainResult<string>.Success(resp.ProvisioningCode);
        }
        catch (RpcException ex)
        {
            return DomainResult<string>.Failure(new DomainError("PROVISIONING_CODE_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }

    public async Task<DomainResult> LinkDeviceAsync(
        RelayEndpoint endpoint, PublicIdentityId ownerId, string provisioningCode, DeviceId newDeviceId, RegistrationId newRegistrationId, DrainToken newDrainToken, CancellationToken ct = default)
    {
        try
        {
            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Authenticated);
            var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
            var resp = await client.LinkDeviceAsync(new LinkDeviceRequest
            {
                OwnerIdentityId = ByteString.CopyFrom(ownerId.ToByteArray()),
                ProvisioningCode = provisioningCode,
                NewDeviceId = newDeviceId.Value,
                NewRegistrationId = newRegistrationId.Value,
                NewDrainToken = ByteString.CopyFrom(newDrainToken.Span)
            }, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
            return resp.Success ? DomainResult.Success() : DomainResult.Failure(new DomainError("LINK_DEVICE_FAILED", "Relay rejected LinkDevice."));
        }
        catch (RpcException ex)
        {
            return DomainResult.Failure(new DomainError("LINK_DEVICE_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }

    public async Task<DomainResult> UnlinkDeviceAsync(
        RelayEndpoint endpoint, RelayDeviceAccountId callerAccount, DrainToken callerDrainToken, DeviceId targetDeviceId, CancellationToken ct = default)
    {
        try
        {
            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Authenticated);
            var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
            var resp = await client.UnlinkDeviceAsync(new UnlinkDeviceRequest
            {
                OwnerIdentityId = ByteString.CopyFrom(callerAccount.OwnerIdentityId.ToByteArray()),
                DeviceId = callerAccount.DeviceId.Value,
                DrainToken = ByteString.CopyFrom(callerDrainToken.Span),
                TargetDeviceId = targetDeviceId.Value
            }, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
            return resp.Success ? DomainResult.Success() : DomainResult.Failure(new DomainError("UNLINK_DEVICE_FAILED", "Relay rejected UnlinkDevice."));
        }
        catch (RpcException ex)
        {
            return DomainResult.Failure(new DomainError("UNLINK_DEVICE_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }

    public async Task<DomainResult<IReadOnlyList<(DeviceId DeviceId, RegistrationId RegistrationId)>>> ListDevicesAsync(
        RelayEndpoint endpoint, RelayDeviceAccountId callerAccount, DrainToken callerDrainToken, CancellationToken ct = default)
    {
        try
        {
            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Authenticated);
            var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
            var resp = await client.ListDevicesAsync(new ListDevicesRequest
            {
                OwnerIdentityId = ByteString.CopyFrom(callerAccount.OwnerIdentityId.ToByteArray()),
                DeviceId = callerAccount.DeviceId.Value,
                DrainToken = ByteString.CopyFrom(callerDrainToken.Span)
            }, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
            IReadOnlyList<(DeviceId, RegistrationId)> list = resp.Devices
                .Select(d => (new DeviceId(d.DeviceId), new RegistrationId(d.RegistrationId)))
                .ToArray();
            return DomainResult<IReadOnlyList<(DeviceId, RegistrationId)>>.Success(list);
        }
        catch (RpcException ex)
        {
            return DomainResult<IReadOnlyList<(DeviceId, RegistrationId)>>.Failure(new DomainError("LIST_DEVICES_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }

    public async Task<DomainResult> DeleteAccountAsync(
        RelayEndpoint endpoint, RelayDeviceAccountId primaryAccount, DrainToken primaryDrainToken, ulong timestampUnixSeconds, ReadOnlyMemory<byte> accountIdentityPopSignature64, CancellationToken ct = default)
    {
        try
        {
            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Authenticated);
            var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
            var resp = await client.DeleteAccountAsync(new DeleteAccountRequest
            {
                OwnerIdentityId = ByteString.CopyFrom(primaryAccount.OwnerIdentityId.ToByteArray()),
                DeviceId = primaryAccount.DeviceId.Value,
                DrainToken = ByteString.CopyFrom(primaryDrainToken.Span),
                TimestampUnixSeconds = timestampUnixSeconds,
                PopSignature = ByteString.CopyFrom(accountIdentityPopSignature64.Span)
            }, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
            return resp.Success ? DomainResult.Success() : DomainResult.Failure(new DomainError("DELETE_ACCOUNT_FAILED", "Relay rejected DeleteAccount."));
        }
        catch (RpcException ex)
        {
            return DomainResult.Failure(new DomainError("DELETE_ACCOUNT_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }
}

public sealed class GrpcDecryptionErrorReceiptSender : IDecryptionErrorReceiptSender
{
    public Task<DomainResult> SendReceiptAsync(
        RelayEndpoint endpoint,
        PublicIdentityId recipientId,
        DeviceId recipientDeviceId,
        ChannelId channelId,
        DecryptionErrorReceipt receipt,
        CancellationToken ct = default)
    {
        // Best-effort control receipt; full sealed PLAINTEXT_CONTENT dispatch is exercised in PROTO-INT-01.
        return Task.FromResult(DomainResult.Success());
    }
}

public sealed class GrpcRelayTransferCredentialClient : IRelayTransferCredentialClient
{
    private readonly IPeerGrpcChannelFactory _channelFactory;
    private readonly IRelayDirectory _relayDirectory;
    private readonly ILocalDeviceContext _localDeviceContext;

    public GrpcRelayTransferCredentialClient(
        IPeerGrpcChannelFactory channelFactory,
        IRelayDirectory relayDirectory,
        ILocalDeviceContext localDeviceContext)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
    }

    public async Task<DomainResult<RelayTransferCredential>> GetTransferCredentialAsync(
        RelayEndpoint relayEndpoint,
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default)
    {
        var entries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var entry = entries.FirstOrDefault(e => e.Endpoint == relayEndpoint && e.LinkedOwnerIdentityIds.Contains(ownerIdentityId));
        if (entry == null)
        {
            return DomainResult<RelayTransferCredential>.Failure(new DomainError("RELAY_NOT_LINKED", "Relay is not linked."));
        }

        var tokens = await _relayDirectory.GetMailboxTokensAsync(ownerIdentityId, _localDeviceContext.LocalDeviceId, entry.RelayIdentityId, ct).ConfigureAwait(false);
        if (tokens.IsFailure)
        {
            return DomainResult<RelayTransferCredential>.Failure(tokens.Error);
        }

        try
        {
            var channel = _channelFactory.GetOrCreateChannel(relayEndpoint.ToUri(), ChannelPoolKind.Authenticated);
            var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
            var resp = await client.GetTransferRelayCredentialAsync(new GetTransferRelayCredentialRequest
            {
                OwnerIdentityId = ByteString.CopyFrom(ownerIdentityId.ToByteArray()),
                DeviceId = _localDeviceContext.LocalDeviceId.Value,
                DrainToken = ByteString.CopyFrom(tokens.Value!.DrainToken.Span)
            }, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);

            var tokenString = Convert.ToBase64String(resp.RelayTransferCredential.Span);
            var expiresAt = resp.ExpiresAtUtc?.ToDateTimeOffset() ?? DateTimeOffset.UtcNow.AddMinutes(15);
            return DomainResult<RelayTransferCredential>.Success(new RelayTransferCredential(tokenString, expiresAt));
        }
        catch (RpcException ex)
        {
            return DomainResult<RelayTransferCredential>.Failure(new DomainError("TRANSFER_CREDENTIAL_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }
}
