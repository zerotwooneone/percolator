using Percolator.Domain.Delivery.Ports;

namespace Percolator.Infrastructure.Transport;

using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// gRPC client for relay-issued zkgroup auth credentials. Infrastructure binds the
/// application-level request to proof-of-possession: the request carries the owner identity's
/// hosted mailbox drain token (relay tenancy) plus an Ed25519 signature over the issuance
/// transcript made with the owner's identity private key.
/// </summary>
public sealed class GrpcRelayAuthCredentialClient : IRelayAuthCredentialClient
{
    private readonly IPeerGrpcChannelFactory _channelFactory;
    private readonly IRelayDirectory _relayDirectory;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly ICryptoEngine _cryptoEngine;

    public GrpcRelayAuthCredentialClient(
        IPeerGrpcChannelFactory channelFactory,
        IRelayDirectory relayDirectory,
        ILocalIdentityKeyStore identityKeyStore,
        ICryptoEngine cryptoEngine)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
    }

    public async Task<DomainResult<AuthCredentialIssuanceResult>> IssueAuthCredentialAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        ulong redemptionTimeEpochSeconds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        // Resolve the owner's mailbox tenancy tokens for this relay.
        var entries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var entry = entries.FirstOrDefault(e => e.Endpoint == endpoint && e.LinkedOwnerIdentityIds.Contains(ownerIdentityId));
        if (entry == null)
        {
            return DomainResult<AuthCredentialIssuanceResult>.Failure(new DomainError(
                "RELAY_NOT_LINKED", "The owner identity has no mailbox on this relay."));
        }

        var tokensResult = await _relayDirectory.GetMailboxTokensAsync(ownerIdentityId, entry.RelayIdentityId, ct).ConfigureAwait(false);
        if (tokensResult.IsFailure)
        {
            return DomainResult<AuthCredentialIssuanceResult>.Failure(new DomainError(
                "MAILBOX_TOKENS_UNAVAILABLE", "Mailbox tokens for this relay are unavailable."));
        }

        var tokens = tokensResult.Value;

        var publicKey = await _identityKeyStore.GetIdentityPublicKeyAsync(ownerIdentityId, ct).ConfigureAwait(false);
        var privateKey = await _identityKeyStore.GetIdentityPrivateKeyAsync(ownerIdentityId, ct).ConfigureAwait(false);
        if (publicKey == null || privateKey == null)
        {
            return DomainResult<AuthCredentialIssuanceResult>.Failure(new DomainError(
                "IDENTITY_KEY_UNAVAILABLE", "The owner identity key material is unavailable."));
        }

        try
        {
            // Signable payload: "Percolator.IssueAuthCredential" || ownerIdentityId(16) || redemptionTime(8, big-endian)
            var prefix = "Percolator.IssueAuthCredential"u8;
            var aciBytes = ownerIdentityId.ToByteArray();
            var payload = new byte[prefix.Length + 16 + 8];
            prefix.CopyTo(payload);
            aciBytes.CopyTo(payload, prefix.Length);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(
                payload.AsSpan(prefix.Length + 16, 8), redemptionTimeEpochSeconds);

            var signature = _cryptoEngine.SignEd25519(privateKey.Span, payload);

            var request = new IssueAuthCredentialRequest
            {
                RoutingToken = ByteString.CopyFrom(tokens.RoutingToken.ToByteArray()),
                DrainToken = ByteString.CopyFrom(tokens.DrainToken.Span),
                OwnerIdentityId = ByteString.CopyFrom(aciBytes),
                RedemptionTimeEpochSeconds = redemptionTimeEpochSeconds,
                IdentityKey = ByteString.CopyFrom(publicKey.Span),
                PopSignature = ByteString.CopyFrom(signature)
            };

            var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri(), ChannelPoolKind.Authenticated);
            var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
            var response = await client.IssueAuthCredentialAsync(request, cancellationToken: ct)
                .ResponseAsync.ConfigureAwait(false);

            if (response.ServerPublicParams.IsEmpty || response.AuthCredentialResponse.IsEmpty)
            {
                return DomainResult<AuthCredentialIssuanceResult>.Failure(new DomainError(
                    "ISSUANCE_RESPONSE_MALFORMED", "Relay returned an empty issuance response."));
            }

            return DomainResult<AuthCredentialIssuanceResult>.Success(new AuthCredentialIssuanceResult(
                ServerPublicParamsBytes.FromSpan(response.ServerPublicParams.Span),
                AuthCredentialResponseBytes.FromSpan(response.AuthCredentialResponse.Span)));
        }
        catch (RpcException ex)
        {
            return DomainResult<AuthCredentialIssuanceResult>.Failure(new DomainError(
                "ISSUANCE_REJECTED", ex.Status.Detail ?? ex.Message));
        }
        finally
        {
            privateKey.Dispose();
        }
    }
}
