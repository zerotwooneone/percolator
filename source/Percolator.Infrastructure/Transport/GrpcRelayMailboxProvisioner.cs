using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Delivery.Model;

namespace Percolator.Infrastructure.Transport;

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Protos;

/// <summary>
/// Production <see cref="IRelayMailboxProvisioner"/> that talks to a relay host over the
/// authenticated relay gRPC surface: mailbox registration and signed pre-key bundle
/// publication (with routing-token owner association).
/// </summary>
public sealed class GrpcRelayMailboxProvisioner : IRelayMailboxProvisioner
{
    private static readonly byte[] RelayIdentityPopPrefix = "Percolator.RelayIdentityPop.v1"u8.ToArray();

    // OPK key ids are allocated read-modify-write (max+1); concurrent publishes for
    // the same owner would collide on vault_onetime_prekeys' unique key, so the
    // allocate-generate-store stretch runs under this gate. Publishes are rare and
    // the critical section is short, so a single process-wide gate suffices.
    private readonly SemaphoreSlim _opkAllocationGate = new(1, 1);

    private readonly IPeerGrpcChannelFactory _channelFactory;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly IPrivatePreKeyStore _preKeyStore;
    private readonly ICryptoEngine _cryptoEngine;

    public GrpcRelayMailboxProvisioner(
        IPeerGrpcChannelFactory channelFactory,
        ILocalIdentityKeyStore identityKeyStore,
        IPrivatePreKeyStore preKeyStore,
        ICryptoEngine cryptoEngine)
    {
        _channelFactory = channelFactory ?? throw new ArgumentNullException(nameof(channelFactory));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _preKeyStore = preKeyStore ?? throw new ArgumentNullException(nameof(preKeyStore));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
    }

    public async Task<DomainResult<MailboxProvisioningStatus>> ProvisionMailboxAsync(
        Domain.Identities.PublicIdentityId ownerIdentityId,
        Domain.Identities.PublicIdentityId relayIdentityId,
        RelayEndpoint endpoint,
        MailboxTokenTriad tokens,
        CancellationToken ct = default)
    {
        var client = CreateClient(endpoint);
        uint registrationId = tokens.RegistrationId.Value;
        var request = new RegisterMailboxRequest
        {
            OwnerIdentityId = ByteString.CopyFrom(tokens.OwnerIdentityId.ToByteArray()),
            DeviceId = tokens.DeviceId.Value,
            RegistrationId = registrationId,
            DeliveryToken = ByteString.CopyFrom(tokens.DeliveryToken.Span),
            DrainToken = ByteString.CopyFrom(tokens.DrainToken.Span)
        };

        using var identityPrivateKey = await _identityKeyStore.GetIdentityPrivateKeyAsync(ownerIdentityId, ct)
            .ConfigureAwait(false);
        var identityPublicKey = await _identityKeyStore.GetIdentityPublicKeyAsync(ownerIdentityId, ct)
            .ConfigureAwait(false);
        if (identityPrivateKey != null && identityPublicKey != null)
        {
            var popMessage = new byte[26 + 16 + 4 + 4];
            System.Text.Encoding.ASCII.GetBytes("Percolator.RegisterMailbox", popMessage.AsSpan(0, 26));
            tokens.OwnerIdentityId.ToByteArray().CopyTo(popMessage, 26);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(popMessage.AsSpan(42, 4), tokens.DeviceId.Value);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(popMessage.AsSpan(46, 4), registrationId);
            var popSignature = _cryptoEngine.SignEd25519(identityPrivateKey.Span, popMessage);

            request.IdentityKey = ByteString.CopyFrom(identityPublicKey.Span);
            request.PopSignature = ByteString.CopyFrom(popSignature);
        }

        try
        {
            var response = await client.RegisterMailboxAsync(request, cancellationToken: ct)
                .ResponseAsync.ConfigureAwait(false);

            if (response.RelaySigningPublicKey.Length == 32)
            {
                var presentedRelayKey = IdentityKey.FromSpan(response.RelaySigningPublicKey.Span);
                if (RelayRegistration.DeriveRelayIdentityId(presentedRelayKey) != relayIdentityId)
                {
                    return DomainResult<MailboxProvisioningStatus>.Failure(new DomainError(
                        "RELAY_SIGNING_KEY_MISMATCH",
                        "Relay signing public key does not match the expected relay identity."));
                }
            }

            if (!response.Success)
            {
                return DomainResult<MailboxProvisioningStatus>.Failure(new DomainError(
                    "RELAY_REGISTER_REJECTED", "Relay rejected mailbox registration."));
            }

            return response.RegistrationStatus switch
            {
                RegistrationStatusProto.RegistrationStatusApproved =>
                    DomainResult<MailboxProvisioningStatus>.Success(MailboxProvisioningStatus.Provisioned),
                RegistrationStatusProto.RegistrationStatusPendingApproval =>
                    DomainResult<MailboxProvisioningStatus>.Success(MailboxProvisioningStatus.PendingApproval),
                _ => DomainResult<MailboxProvisioningStatus>.Failure(new DomainError(
                    "RELAY_REGISTER_MALFORMED",
                    "Relay returned a successful registration without a registration status.")),
            };
        }
        catch (RpcException ex)
        {
            return DomainResult<MailboxProvisioningStatus>.Failure(new DomainError(
                "RELAY_REGISTER_FAILED",
                $"Mailbox registration RPC failed [{ex.StatusCode}]: {ex.Status.Detail ?? ex.Message}"));
        }
    }

    public async Task<DomainResult<IdentityKey>> ProbeRelayIdentityAsync(
        RelayEndpoint endpoint,
        CancellationToken ct = default)
    {
        var challengeNonce = RandomNumberGenerator.GetBytes(32);
        var request = new GetRelayIdentityRequest
        {
            ChallengeNonce = ByteString.CopyFrom(challengeNonce)
        };

        try
        {
            var client = CreateClient(endpoint);
            var response = await client.GetRelayIdentityAsync(request, cancellationToken: ct)
                .ResponseAsync.ConfigureAwait(false);

            if (response.RelaySigningPublicKey.Length != 32 || response.PopSignature.Length != 64)
            {
                return DomainResult<IdentityKey>.Failure(new DomainError(
                    "RELAY_IDENTITY_INVALID",
                    "Relay returned a malformed identity response."));
            }

            var relayKey = IdentityKey.FromSpan(response.RelaySigningPublicKey.Span);
            var popMessage = new byte[RelayIdentityPopPrefix.Length + 32 + 32];
            RelayIdentityPopPrefix.CopyTo(popMessage, 0);
            relayKey.Span.CopyTo(popMessage.AsSpan(RelayIdentityPopPrefix.Length, 32));
            challengeNonce.CopyTo(popMessage, RelayIdentityPopPrefix.Length + 32);

            if (!_cryptoEngine.VerifyEd25519Signature(relayKey, popMessage, response.PopSignature.Span))
            {
                return DomainResult<IdentityKey>.Failure(new DomainError(
                    "RELAY_IDENTITY_POP_INVALID",
                    "Relay identity proof-of-possession verification failed."));
            }

            return DomainResult<IdentityKey>.Success(relayKey);
        }
        catch (RpcException ex)
        {
            return DomainResult<IdentityKey>.Failure(new DomainError(
                "RELAY_IDENTITY_PROBE_FAILED",
                $"Relay identity probe RPC failed: {ex.Status.Detail ?? ex.Message}"));
        }
    }

    public async Task<DomainResult> PublishPreKeyBundleAsync(
        Domain.Identities.PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        RelayEndpoint endpoint,
        MailboxTokenTriad tokens,
        uint newOneTimePreKeyCount,
        uint newPqOneTimePreKeyCount,
        CancellationToken ct = default)
    {

        var publicKey = await _identityKeyStore.GetIdentityPublicKeyAsync(ownerIdentityId, ct)
            .ConfigureAwait(false);
        var signedPreKey = await _preKeyStore.GetSignedPreKeyAsync(ownerIdentityId, deviceId, ct)
            .ConfigureAwait(false);
        var pqSignedPreKey = await _preKeyStore.GetPqSignedPreKeyAsync(ownerIdentityId, deviceId, cancellationToken: ct)
            .ConfigureAwait(false);

        if (publicKey == null || signedPreKey == null || pqSignedPreKey == null)
        {
            pqSignedPreKey?.PrivateKey.Dispose();
            return DomainResult.Failure(new DomainError(
                "KEY_MATERIAL_MISSING",
                "Local identity, signed pre-key, or PQ signed pre-key material is unavailable for publishing."));
        }

        // The PQSPK clone returned by the store is owned by the caller — only the private
        // half needs disposal; the public half and signature are published, not secrets.
        using var pqSpkPrivate = pqSignedPreKey.PrivateKey;

        // Generate and persist the requested batch of fresh OPKs under the
        // allocation gate — see _opkAllocationGate's comment. The outer finally
        // covers the whole method so a faulted generate/store can't leave private
        // key material undisposed.
        var generated = new List<OneTimePreKeyMaterial>((int)newOneTimePreKeyCount);
        var generatedPq = new List<PqPreKeyMaterial>((int)newPqOneTimePreKeyCount);
        try
        {
            var opkProtos = new List<OneTimePreKeyProto>((int)newOneTimePreKeyCount);
            var pqOpkProtos = new List<PqPreKeyProto>((int)newPqOneTimePreKeyCount);
            if (newOneTimePreKeyCount > 0 || newPqOneTimePreKeyCount > 0)
            {
                await _opkAllocationGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (newOneTimePreKeyCount > 0)
                    {
                        uint startId = await _preKeyStore
                            .GetNextOneTimePreKeyIdAsync(ownerIdentityId, deviceId, ct)
                            .ConfigureAwait(false);

                        for (var i = 0; i < newOneTimePreKeyCount; i++)
                        {
                            var (opkPrivate, opkPublic) = _cryptoEngine.GenerateEphemeralKeyPair();
                            var keyId = startId + (uint)i;
                            generated.Add(new OneTimePreKeyMaterial(keyId, opkPrivate, opkPublic));
                            opkProtos.Add(new OneTimePreKeyProto
                            {
                                KeyId = keyId,
                                PublicKey = ByteString.CopyFrom(opkPublic.Span)
                            });
                        }

                        await _preKeyStore.StoreOneTimePreKeysAsync(ownerIdentityId, deviceId, generated, ct)
                            .ConfigureAwait(false);
                    }

                    if (newPqOneTimePreKeyCount > 0)
                    {
                        // Every PQOPK carries an Ed25519 signature over its 1,569-byte public
                        // key, produced by the owner identity key — consumers verify it in PQXDH.
                        var identityPrivate = await _identityKeyStore
                            .GetIdentityPrivateKeyAsync(ownerIdentityId, ct)
                            .ConfigureAwait(false);
                        if (identityPrivate == null)
                        {
                            return DomainResult.Failure(new DomainError(
                                "KEY_MATERIAL_MISSING",
                                "Local identity private key is unavailable for signing PQ one-time pre-keys."));
                        }

                        try
                        {
                            var pqStartId = await _preKeyStore
                                .GetNextPqPreKeyIdAsync(ownerIdentityId, deviceId, ct)
                                .ConfigureAwait(false);

                            for (var i = 0; i < newPqOneTimePreKeyCount; i++)
                            {
                                var (pqPrivate, pqPublic) = _cryptoEngine.GeneratePqPreKeyPair();
                                var keyId = new PqPreKeyId(pqStartId.Value + (uint)i);
                                var signature = DeviceLinkProof.FromSpan(
                                    _cryptoEngine.SignEd25519(identityPrivate.Span, pqPublic.Span));
                                generatedPq.Add(new PqPreKeyMaterial(keyId, pqPrivate, pqPublic, signature));
                                pqOpkProtos.Add(new PqPreKeyProto
                                {
                                    KeyId = keyId.Value,
                                    PublicKey = ByteString.CopyFrom(pqPublic.Span),
                                    Signature = ByteString.CopyFrom(signature.Span)
                                });
                            }
                        }
                        finally
                        {
                            identityPrivate.Dispose();
                        }

                        await _preKeyStore.StorePqOneTimePreKeysAsync(ownerIdentityId, deviceId, generatedPq, ct)
                            .ConfigureAwait(false);
                    }
                }
                finally
                {
                    _opkAllocationGate.Release();
                }
            }

            // Flat, drain-token-authenticated publish matching Signal's PUT /v2/keys.
            // No owner identity and no outer signature — the mailbox routing token is the
            // storage key and the drain token proves write authorization.
            var request = new PublishPreKeyBundleRequest
            {
                OwnerIdentityId = ByteString.CopyFrom(tokens.OwnerIdentityId.ToByteArray()),
                DrainToken = ByteString.CopyFrom(tokens.DrainToken.Span),
                DeviceId = deviceId.Value,
                RegistrationId = tokens.RegistrationId.Value,
                IdentityKey = ByteString.CopyFrom(publicKey.Span),
                SignedPrekeyId = signedPreKey.KeyId.Value,
                SignedPrekey = ByteString.CopyFrom(signedPreKey.PublicKey.Span),
                PrekeySignature = ByteString.CopyFrom(signedPreKey.Signature.Span),
                PqLastResortPrekey = new PqPreKeyProto
                {
                    KeyId = pqSignedPreKey.KeyId.Value,
                    PublicKey = ByteString.CopyFrom(pqSignedPreKey.PublicKey.Span),
                    Signature = ByteString.CopyFrom(pqSignedPreKey.Signature.Span)
                }
            };
            request.OneTimePrekeys.AddRange(opkProtos);
            request.PqOneTimePrekeys.AddRange(pqOpkProtos);

            try
            {
                var client = CreateClient(endpoint);
                var response = await client.PublishPreKeyBundleAsync(
                    request,
                    cancellationToken: ct).ResponseAsync.ConfigureAwait(false);

                return response.Success
                    ? DomainResult.Success()
                    : DomainResult.Failure(new DomainError(
                        "RELAY_PUBLISH_REJECTED", "Relay rejected the published pre-key bundle."));
            }
            catch (RpcException ex)
            {
                return DomainResult.Failure(new DomainError(
                    "RELAY_PUBLISH_FAILED",
                    $"Pre-key bundle publish RPC failed: {ex.Status.Detail ?? ex.Message}"));
            }
        }
        finally
        {
            foreach (var material in generated)
            {
                material.PrivateKey.Dispose();
            }

            foreach (var material in generatedPq)
            {
                material.PrivateKey.Dispose();
            }
        }
    }

    public async Task<DomainResult<RelayPreKeyStatus>> GetPreKeyStatusAsync(
        DeviceId deviceId,
        RelayEndpoint endpoint,
        MailboxTokenTriad tokens,
        CancellationToken ct = default)
    {
        var request = new GetPreKeyStatusRequest
        {
            OwnerIdentityId = ByteString.CopyFrom(tokens.OwnerIdentityId.ToByteArray()),
            DrainToken = ByteString.CopyFrom(tokens.DrainToken.Span),
            DeviceId = deviceId.Value
        };

        try
        {
            var client = CreateClient(endpoint);
            var response = await client.GetPreKeyStatusAsync(request, cancellationToken: ct)
                .ResponseAsync.ConfigureAwait(false);

            if (response.Found && !response.HasSignedPrekeyId)
            {
                return DomainResult<RelayPreKeyStatus>.Failure(new DomainError(
                    "PREKEY_STATUS_INVALID", "Relay returned a found pre-key status without a signed pre-key id."));
            }

            var status = response.Found
                ? new RelayPreKeyStatus(true, response.OneTimePrekeyCount, new SignedPreKeyId(response.SignedPrekeyId), response.PqOneTimePrekeyCount)
                : new RelayPreKeyStatus(false, 0, SignedPreKeyId.None, 0);
            return DomainResult<RelayPreKeyStatus>.Success(status);
        }
        catch (RpcException ex)
        {
            return DomainResult<RelayPreKeyStatus>.Failure(new DomainError(
                "RELAY_PREKEY_STATUS_FAILED",
                $"Pre-key status RPC failed: {ex.Status.Detail ?? ex.Message}"));
        }
    }

    private AuthenticatedRelayService.AuthenticatedRelayServiceClient CreateClient(RelayEndpoint endpoint)
    {
        var channel = _channelFactory.GetOrCreateChannel(endpoint.ToUri());
        return new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);
    }
}
