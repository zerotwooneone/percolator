using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Infrastructure.Adapters;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;
using Percolator.PluginSdk.Profiles;

public sealed class PreKeyBundleProviderAdapter : IPreKeyBundleProvider
{
    private readonly IRelayPreKeyRepository? _preKeyRepository;
    private readonly IPeerGrpcChannelFactory _channelFactory;
    private readonly IPeerMailboxRoutingRepository _routingRepository;
    private readonly IRelayDirectory _relayDirectory;
    private readonly ILocalDeviceContext _localDeviceContext;

    public PreKeyBundleProviderAdapter(
        IPeerMailboxRoutingRepository routingRepository,
        IPeerGrpcChannelFactory channelFactory,
        IRelayDirectory relayDirectory,
        ILocalDeviceContext localDeviceContext)
        : this(routingRepository, channelFactory, relayDirectory, localDeviceContext, preKeyRepository: null)
    {
    }

    public PreKeyBundleProviderAdapter(
        IPeerMailboxRoutingRepository routingRepository,
        IPeerGrpcChannelFactory channelFactory,
        IRelayDirectory relayDirectory,
        ILocalDeviceContext localDeviceContext,
        IRelayPreKeyRepository? preKeyRepository)
    {
        _routingRepository = routingRepository ?? throw new ArgumentNullException(nameof(routingRepository));
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _preKeyRepository = preKeyRepository;
    }

    public async Task<DomainResult<PreKeyBundle>> FetchAuthenticatedAsync(
        PublicIdentityId requesterId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId targetIdentityId,
        DeviceId? targetDeviceId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayEndpoint);

        var entries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var entry = entries.FirstOrDefault(e => e.Endpoint == relayEndpoint && e.LinkedOwnerIdentityIds.Contains(requesterId));
        if (entry == null)
        {
            return DomainResult<PreKeyBundle>.Failure(new DomainError(
                "EXCHANGE_NOT_LINKED", $"Requester {requesterId} has no linked mailbox on relay {relayEndpoint}."));
        }

        var localDeviceId = _localDeviceContext.LocalDeviceId;
        var tokensResult = await _relayDirectory.GetMailboxTokensAsync(requesterId, localDeviceId, entry.RelayIdentityId, ct).ConfigureAwait(false);
        if (tokensResult.IsFailure)
        {
            return DomainResult<PreKeyBundle>.Failure(tokensResult.Error);
        }

        var tokens = tokensResult.Value;
        var request = new FetchPreKeyBundleRequestProto
        {
            OwnerIdentityId = ByteString.CopyFrom(requesterId.ToByteArray()),
            DeviceId = localDeviceId.Value,
            DrainToken = ByteString.CopyFrom(tokens.DrainToken.Span),
            TargetIdentityId = ByteString.CopyFrom(targetIdentityId.ToByteArray())
        };
        if (targetDeviceId.HasValue)
        {
            request.TargetDeviceId = targetDeviceId.Value.Value;
        }

        try
        {
            var uri = ToUri(relayEndpoint);
            var channel = _channelFactory.GetOrCreateChannel(uri, ChannelPoolKind.Authenticated);
            var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
            var response = await client.FetchPreKeyBundleAsync(request, cancellationToken: ct);

            if (response.PqPrekeyId == 0 || response.PqPrekey.Length != 1569 || response.PqPrekeySignature.Length != 64)
            {
                return DomainResult<PreKeyBundle>.Failure(new DomainError(
                    "PREKEY_BUNDLE_INVALID_PQ",
                    "Fetched bundle is missing valid PQ pre-key material."));
            }

            if (response.DeviceId == 0)
            {
                return DomainResult<PreKeyBundle>.Failure(new DomainError(
                    "PREKEY_BUNDLE_MISSING_DEVICE_ID",
                    "Fetched bundle is missing the required selected device id."));
            }

            var responseDeviceId = new DeviceId(response.DeviceId);
            if (targetDeviceId.HasValue && responseDeviceId != targetDeviceId.Value)
            {
                return DomainResult<PreKeyBundle>.Failure(new DomainError(
                    "PREKEY_BUNDLE_DEVICE_MISMATCH",
                    $"Requested device {targetDeviceId.Value.Value}, but relay returned bundle for device {response.DeviceId}."));
            }

            var identityKey = IdentityKey.FromSpan(response.IdentityKey.Span);
            var signedPreKey = DhPublicKey.FromSpan(response.SignedPrekey.Span);
            var prekeySig = DeviceLinkProof.FromSpan(response.PrekeySignature.Span);
            DhPublicKey? otpk = response.OneTimePrekey != null && !response.OneTimePrekey.IsEmpty
                ? DhPublicKey.FromSpan(response.OneTimePrekey.Span)
                : null;

            if (response.RegistrationId is 0 or > 16383)
            {
                return DomainResult<PreKeyBundle>.Failure(new DomainError(
                    "PREKEY_BUNDLE_INVALID_REGISTRATION_ID",
                    $"Relay returned invalid registration id {response.RegistrationId}."));
            }

            var registrationId = new RegistrationId(response.RegistrationId);
            if (response.SignedPrekeyId == 0)
            {
                return DomainResult<PreKeyBundle>.Failure(new DomainError(
                    "PREKEY_BUNDLE_MISSING_SPK_ID",
                    "Fetched bundle is missing a signed pre-key id."));
            }

            var bundle = new PreKeyBundle(
                responseDeviceId,
                registrationId,
                identityKey,
                signedPreKey,
                prekeySig,
                new SignedPreKeyId(response.SignedPrekeyId),
                new PqPreKeyId(response.PqPrekeyId),
                PqPreKeyPublicBytes.FromSpan(response.PqPrekey.Span),
                DeviceLinkProof.FromSpan(response.PqPrekeySignature.Span),
                otpk,
                response.OneTimePrekeyId);

            return DomainResult<PreKeyBundle>.Success(bundle);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            return DomainResult<PreKeyBundle>.Failure(new DomainError(
                "PREKEY_BUNDLE_NOT_FOUND",
                $"Remote relay RPC error: {ex.Status.Detail ?? ex.Message}"));
        }
        catch (RpcException ex)
        {
            return DomainResult<PreKeyBundle>.Failure(new DomainError(
                ex.StatusCode.ToString(),
                $"Remote relay RPC error: {ex.Status.Detail ?? ex.Message}"));
        }
        catch (Exception ex)
        {
            return DomainResult<PreKeyBundle>.Failure(new DomainError(
                "PREKEY_BUNDLE_FETCH_FAILED",
                $"Failed to fetch remote prekey bundle: {ex.Message}"));
        }
    }

    public async Task<DomainResult<PreKeyBundle>> FetchConsumableBundleAsync(
        PublicIdentityId requesterId,
        PublicIdentityId peerId,
        DeviceId? deviceId = null,
        RelayEndpoint? relayEndpoint = null,
        CancellationToken ct = default)
    {
        if (!requesterId.IsValid)
        {
            return DomainResult<PreKeyBundle>.Failure(new DomainError(
                "INVALID_REQUESTER_ID",
                "Requester identity is invalid."));
        }

        var targetDevice = deviceId ?? DeviceId.Primary;

        PeerMailboxRoutingCapability? routingCapability = null;
        if (relayEndpoint != null)
        {
            var routes = await _routingRepository.GetRoutesForPeerAsync(requesterId, peerId, ct).ConfigureAwait(false);
            routingCapability = routes.FirstOrDefault(r => r.RelayEndpoint == relayEndpoint);
        }

        routingCapability ??= await _routingRepository.GetByPeerIdAsync(requesterId, peerId, ct).ConfigureAwait(false);
        if (routingCapability == null)
        {
            return DomainResult<PreKeyBundle>.Failure(new DomainError(
                "PREKEY_BUNDLE_NOT_FOUND",
                $"No prekey bundle hosted for peer '{peerId}'."));
        }

        if (_preKeyRepository != null)
        {
            var consumed = await _preKeyRepository.ConsumePreKeyBundleAsync(new RelayDeviceAccountId(peerId, targetDevice), ct).ConfigureAwait(false);
            if (consumed != null)
            {
                return DomainResult<PreKeyBundle>.Success(consumed);
            }
        }

        var effectiveEndpoint = relayEndpoint ?? routingCapability.RelayEndpoint;
        if (effectiveEndpoint != null)
        {
            return await FetchAuthenticatedAsync(requesterId, effectiveEndpoint, peerId, deviceId, ct).ConfigureAwait(false);
        }

        return DomainResult<PreKeyBundle>.Failure(new DomainError(
            "PREKEY_BUNDLE_NOT_FOUND",
            $"No prekey bundle hosted for peer '{peerId}'."));
    }

    private static Uri ToUri(RelayEndpoint endpoint) => endpoint.ToUri();
}
