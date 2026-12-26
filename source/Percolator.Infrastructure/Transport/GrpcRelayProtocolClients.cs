namespace Percolator.Infrastructure.Transport;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.PluginSdk.Profiles;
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
                TargetIdentityId = ByteString.CopyFrom(targetId.ToByteArray())
            };
            if (deviceId.HasValue)
            {
                request.DeviceId = deviceId.Value.Value;
            }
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

            if (response.RegistrationId is 0 or > 16383)
            {
                return DomainResult<PreKeyBundle>.Failure(new DomainError("PREKEY_REGISTRATION_ID_INVALID", $"Relay returned invalid registration id {response.RegistrationId}."));
            }

            if (response.SignedPrekeyId == 0)
            {
                return DomainResult<PreKeyBundle>.Failure(new DomainError("PREKEY_SPK_ID_INVALID", "Relay returned a pre-key bundle without a signed pre-key id."));
            }

            if (response.PqPrekeyId == 0 || response.PqPrekey.Length != 1569 || response.PqPrekeySignature.Length != 64)
            {
                return DomainResult<PreKeyBundle>.Failure(new DomainError("PREKEY_BUNDLE_INVALID_PQ", "Relay returned a bundle missing valid PQ pre-key material."));
            }

            var regId = new RegistrationId(response.RegistrationId);
            DhPublicKey? otpk = response.OneTimePrekey != null && !response.OneTimePrekey.IsEmpty
                ? DhPublicKey.FromSpan(response.OneTimePrekey.Span)
                : null;

            return DomainResult<PreKeyBundle>.Success(new PreKeyBundle(
                selectedDevice,
                regId,
                IdentityKey.FromSpan(response.IdentityKey.Span),
                DhPublicKey.FromSpan(response.SignedPrekey.Span),
                DeviceLinkProof.FromSpan(response.PrekeySignature.Span),
                new SignedPreKeyId(response.SignedPrekeyId),
                new PqPreKeyId(response.PqPrekeyId),
                PqPreKeyPublicBytes.FromSpan(response.PqPrekey.Span),
                DeviceLinkProof.FromSpan(response.PqPrekeySignature.Span),
                otpk,
                response.OneTimePrekeyId));
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            return DomainResult<PreKeyBundle>.Failure(new DomainError("PREKEY_BUNDLE_NOT_FOUND", ex.Status.Detail ?? ex.Message));
        }
        catch (RpcException ex)
        {
            return DomainResult<PreKeyBundle>.Failure(new DomainError("PREKEY_FETCH_FAILED", ex.Status.Detail ?? ex.Message));
        }
        catch (Exception ex)
        {
            return DomainResult<PreKeyBundle>.Failure(new DomainError("PREKEY_FETCH_FAILED", $"Malformed relay pre-key bundle: {ex.Message}"));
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
    private readonly IPeerGrpcChannelFactory _channelFactory;
    private readonly NativeSealedSenderAdapter _sealedSender;
    private readonly DeliveryCertificateProvider _deliveryCertificateProvider;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IPeerMailboxRoutingRepository _routingRepository;
    private readonly IPeerContactRepository _contactRepository;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly IPeerDeviceRegistrationStore _deviceRegistrationStore;
    private readonly IPeerIdentityKeyPinStore _identityKeyPinStore;
    private readonly Percolator.Application.Services.GroupSendEndorsementCoordinator _endorsementCoordinator;
    private readonly Percolator.Domain.Channels.Ports.IChannelRepository _channelRepository;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IDateTimeProvider _timeProvider;

    public GrpcDecryptionErrorReceiptSender(
        IPeerGrpcChannelFactory channelFactory,
        NativeSealedSenderAdapter sealedSender,
        DeliveryCertificateProvider deliveryCertificateProvider,
        IRelayDirectory relayDirectory,
        IPeerMailboxRoutingRepository routingRepository,
        IPeerContactRepository contactRepository,
        ILocalIdentityKeyStore identityKeyStore,
        IPeerDeviceRegistrationStore deviceRegistrationStore,
        IPeerIdentityKeyPinStore identityKeyPinStore,
        Percolator.Application.Services.GroupSendEndorsementCoordinator endorsementCoordinator,
        Percolator.Domain.Channels.Ports.IChannelRepository channelRepository,
        ILocalDeviceContext localDeviceContext,
        IDateTimeProvider timeProvider)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
        _sealedSender = sealedSender ?? throw new ArgumentNullException(nameof(sealedSender));
        _deliveryCertificateProvider = deliveryCertificateProvider ?? throw new ArgumentNullException(nameof(deliveryCertificateProvider));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _routingRepository = routingRepository ?? throw new ArgumentNullException(nameof(routingRepository));
        _contactRepository = contactRepository ?? throw new ArgumentNullException(nameof(contactRepository));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _deviceRegistrationStore = deviceRegistrationStore ?? throw new ArgumentNullException(nameof(deviceRegistrationStore));
        _identityKeyPinStore = identityKeyPinStore ?? throw new ArgumentNullException(nameof(identityKeyPinStore));
        _endorsementCoordinator = endorsementCoordinator ?? throw new ArgumentNullException(nameof(endorsementCoordinator));
        _channelRepository = channelRepository ?? throw new ArgumentNullException(nameof(channelRepository));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<DomainResult> SendReceiptAsync(
        RelayEndpoint endpoint,
        PublicIdentityId recipientId,
        DeviceId recipientDeviceId,
        ChannelId channelId,
        DecryptionErrorReceipt receipt,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(receipt);

        try
        {
            var entries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
            var relayEntry = entries.FirstOrDefault(e => e.Endpoint == endpoint && e.LinkedOwnerIdentityIds.Count > 0);
            if (relayEntry == null)
            {
                return DomainResult.Failure(new DomainError("RELAY_NOT_LINKED", "No linked owner found for receipt relay."));
            }

            var ownerId = relayEntry.LinkedOwnerIdentityIds[0];
            var localDeviceId = _localDeviceContext.LocalDeviceId;
            var tokensResult = await _relayDirectory.GetMailboxTokensAsync(ownerId, localDeviceId, relayEntry.RelayIdentityId, ct).ConfigureAwait(false);
            if (tokensResult.IsFailure)
            {
                return DomainResult.Failure(tokensResult.Error!);
            }

            using var drainToken = tokensResult.Value!.DrainToken;
            var certResult = await _deliveryCertificateProvider.GetOrRefreshAsync(
                endpoint,
                new RelayDeviceAccountId(ownerId, localDeviceId),
                drainToken,
                ct).ConfigureAwait(false);
            if (certResult.IsFailure)
            {
                return DomainResult.Failure(certResult.Error!);
            }

            var contact = await _contactRepository.GetByPeerIdAsync(ownerId, recipientId, ct).ConfigureAwait(false);
            var recipientKey = contact?.PrimaryPublicKey
                ?? await _identityKeyPinStore.GetPinnedKeyAsync(ownerId, recipientId, ct).ConfigureAwait(false);
            if (recipientKey == null)
            {
                return DomainResult.Failure(new DomainError("MISSING_RECIPIENT_IDENTITY_KEY", "Recipient identity key unavailable for receipt."));
            }

            using var senderPriv = await _identityKeyStore.GetIdentityPrivateKeyAsync(ownerId, ct).ConfigureAwait(false);
            if (senderPriv == null)
            {
                return DomainResult.Failure(new DomainError("MISSING_SENDER_IDENTITY_KEY", "Local identity private key unavailable for receipt."));
            }

            var route = await _routingRepository.GetRouteForExchangeAsync(ownerId, recipientId, relayEntry.RelayIdentityId, _timeProvider.UtcNow, ct).ConfigureAwait(false);
            GroupSendFullTokenBytes? singleMemberGroupToken = null;
            if (route?.DeliveryToken == null)
            {
                var group = await _channelRepository.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
                if (group != null &&
                    group.ActiveMembers.Any(m => m.Id == ownerId) &&
                    group.ActiveMembers.Any(m => m.Id == recipientId))
                {
                    var gse = await _endorsementCoordinator.BuildSingleMemberTokenAsync(channelId, ownerId, recipientId, ct).ConfigureAwait(false);
                    if (gse.IsSuccess)
                    {
                        singleMemberGroupToken = gse.Value;
                    }
                }
            }

            if (route?.DeliveryToken == null && singleMemberGroupToken == null)
            {
                return DomainResult.Failure(new DomainError("MISSING_DELIVERY_TOKEN", "Recipient delivery token unavailable for receipt."));
            }

            var receiptProto = new DecryptionErrorReceiptProto
            {
                OriginalSenderId = ByteString.CopyFrom(receipt.OriginalSenderId.ToByteArray()),
                OriginalSenderDeviceId = receipt.OriginalSenderDeviceId.Value,
                OriginalTimestampUnixMs = receipt.OriginalTimestampUnixMs,
                ContentHint = (uint)receipt.ContentHint,
                ChannelId = ByteString.CopyFrom(channelId.ToByteArray())
            };

            var sealedBytes = _sealedSender.EncryptV1(
                senderPriv.Span,
                recipientKey.Span,
                certResult.Value!.Span,
                Signal.Interop.SignalCrypto.CiphertextTypePlaintext,
                (uint)DecryptionErrorContentHint.Default,
                receiptProto.ToByteArray(),
                channelId.ToByteArray());

            var regMap = await _deviceRegistrationStore.GetDeviceMapAsync(ownerId, recipientId, relayEntry.RelayIdentityId, ct).ConfigureAwait(false);
            regMap.TryGetValue(recipientDeviceId, out var regId);

            var enqueueReq = new EnqueueMailboxRequestProto
            {
                TargetIdentityId = ByteString.CopyFrom(recipientId.ToByteArray()),
                Ephemeral = false,
                Urgent = true,
                EnvelopeType = 2u // PLAINTEXT_CONTENT
            };
            if (route?.DeliveryToken != null)
            {
                enqueueReq.DeliveryToken = ByteString.CopyFrom(route.DeliveryToken.Span);
            }
            else
            {
                enqueueReq.GroupSendToken = ByteString.CopyFrom(singleMemberGroupToken!.Span);
            }
            enqueueReq.DeviceEnvelopes[recipientDeviceId.Value] = new DeviceEnvelopeProto
            {
                RegistrationId = regId.IsValid ? regId.Value : 1u,
                Payload = ByteString.CopyFrom(sealedBytes)
            };

            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Unauthenticated);
            var client = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(channel);
            var resp = await client.EnqueueMailboxAsync(enqueueReq, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
            return resp.Success
                ? DomainResult.Success()
                : DomainResult.Failure(new DomainError("RECEIPT_SEND_FAILED", resp.ErrorMessage ?? "Relay rejected decryption error receipt."));
        }
        catch (RpcException ex)
        {
            return DomainResult.Failure(new DomainError("RECEIPT_SEND_FAILED", ex.Status.Detail ?? ex.Message));
        }
    }
}

public sealed class GrpcRelayTransferCredentialClient : IRelayTransferCredentialClient
{
    private readonly IPeerGrpcChannelFactory _channelFactory;
    private readonly Microsoft.Extensions.DependencyInjection.IServiceScopeFactory _scopeFactory;
    private readonly ILocalDeviceContext _localDeviceContext;

    public GrpcRelayTransferCredentialClient(
        IPeerGrpcChannelFactory channelFactory,
        Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopeFactory,
        ILocalDeviceContext localDeviceContext)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
    }

    public async Task<DomainResult<RelayTransferCredential>> GetTransferCredentialAsync(
        RelayEndpoint relayEndpoint,
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var relayDirectory = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IRelayDirectory>(scope.ServiceProvider);
        var entries = await relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var entry = entries.FirstOrDefault(e => e.Endpoint == relayEndpoint && e.LinkedOwnerIdentityIds.Contains(ownerIdentityId));
        if (entry == null)
        {
            return DomainResult<RelayTransferCredential>.Failure(new DomainError("RELAY_NOT_LINKED", "Relay is not linked."));
        }

        var tokens = await relayDirectory.GetMailboxTokensAsync(ownerIdentityId, _localDeviceContext.LocalDeviceId, entry.RelayIdentityId, ct).ConfigureAwait(false);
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
