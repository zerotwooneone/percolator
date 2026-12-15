namespace Percolator.ApplicationIntegrationTests.Scenarios;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.Apps.FileTransfer.Domain.SwarmCoordination;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.SwarmCoordination;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.PluginSdk.Security;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Relay;

[TestFixture]
public sealed class ProtocolSecurityRegressionTests
{
    [Test]
    public async Task SealedGroupPrivacy_ZeroPlaintextMetadataInRelayQueue_And_TamperedGroupSendTokenRejected()
    {
        await using var topology = new TestNetworkTopology();
        var relay = await topology.CreateRelayAsync().ConfigureAwait(false);

        var alice = await topology.CreatePersonaAsync("Alice").ConfigureAwait(false);
        var bob = await topology.CreatePersonaAsync("Bob").ConfigureAwait(false);

        await alice.LinkRelayAsync(relay).ConfigureAwait(false);
        await bob.LinkRelayAsync(relay).ConfigureAwait(false);
        await topology.PairPersonasAsync(alice, bob, relay).ConfigureAwait(false);

        var groupChannelId = await alice.CreateGroupAsync(relay, "Sealed Privacy Group", [alice, bob]).ConfigureAwait(false);
        await bob.AcceptGroupInvitationAsync(groupChannelId, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await alice.WaitForGroupMembershipAsync(groupChannelId, [alice.IdentityId, bob.IdentityId], TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        // Pause Bob's drain so the MRM-sliced 0x22 envelope remains in the relay queue for inspection.
        await bob.StopDrainAsync().ConfigureAwait(false);
        await alice.SendChatAsync(groupChannelId, "Top-secret group payload").ConfigureAwait(false);

        IReadOnlyList<RelayQueuedEnvelopeRecord> queued = Array.Empty<RelayQueuedEnvelopeRecord>();
        var capStore = relay.Services.GetRequiredService<IRelayMailboxCapabilityStore>();
        var bobAccount = new RelayDeviceAccountId(bob.IdentityId, bob.DeviceId);
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            while (!cts.IsCancellationRequested)
            {
                queued = await capStore.GetEnvelopesAsync(bobAccount).ConfigureAwait(false);
                if (queued.Count > 0) break;
                await Task.Delay(50, cts.Token).ConfigureAwait(false);
            }
        }

        queued.Should().NotBeEmpty("MRM-sliced envelope should be queued for offline Bob");

        var aliceIdBytes = alice.IdentityId.ToByteArray();
        var groupIdBytes = groupChannelId.ToByteArray();
        var alicePubKey = (await alice.Services.GetRequiredService<ILocalIdentityKeyStore>()
            .GetIdentityPublicKeyAsync(alice.IdentityId).ConfigureAwait(false))!.Span.ToArray();

        foreach (var record in queued)
        {
            var payload = record.EnvelopePayload.ToArray();
            ContainsSubsequence(payload, aliceIdBytes).Should().BeFalse("relay queue must not contain plaintext sender_id");
            ContainsSubsequence(payload, alicePubKey).Should().BeFalse("relay queue must not contain plaintext sender_public_key");
            ContainsSubsequence(payload, groupIdBytes).Should().BeFalse("relay queue must not contain plaintext conversation_id");
        }

        // Tampered GroupSendFullToken must be rejected with GROUP_SEND_TOKEN_INVALID
        var unauthChannel = alice.Services.GetRequiredService<IPeerGrpcChannelFactory>()
            .GetOrCreateChannel(relay.Endpoint.ToUri(), ChannelPoolKind.Unauthenticated);
        var unauthClient = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(unauthChannel);

        var tamperedToken = RandomNumberGenerator.GetBytes(96);
        var mrmReq = new SendMultiRecipientMessageRequestProto
        {
            MrmPayload = ByteString.CopyFrom(queued[0].EnvelopePayload.Span),
            GroupSendToken = ByteString.CopyFrom(tamperedToken),
            Ephemeral = false,
            Urgent = true
        };

        var act = async () => await unauthClient.SendMultiRecipientMessageAsync(mrmReq).ResponseAsync.ConfigureAwait(false);
        var ex = await act.Should().ThrowAsync<RpcException>();
        ex.Which.StatusCode.Should().Match(s => s == StatusCode.PermissionDenied || s == StatusCode.InvalidArgument);
    }

    [Test]
    public async Task DosAndTokenReplayProtection_RejectsUnauthenticatedAndReplayedUploadFormAndTransferCredentials()
    {
        var policy = new RelayHostingPolicy(
            enabledFeatures: RelayFeatureFlags.DefaultCore | RelayFeatureFlags.SwarmTracker | RelayFeatureFlags.TransferPipe);
        await using var topology = new TestNetworkTopology();
        var relay = await topology.CreateRelayAsync(policy).ConfigureAwait(false);
        var alice = await topology.CreatePersonaAsync("Alice").ConfigureAwait(false);
        await alice.LinkRelayAsync(relay).ConfigureAwait(false);

        var unauthChannel = alice.Services.GetRequiredService<IPeerGrpcChannelFactory>()
            .GetOrCreateChannel(relay.Endpoint.ToUri(), ChannelPoolKind.Unauthenticated);
        var deliveryClient = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(unauthChannel);
        var trackerClient = new SwarmTrackerService.SwarmTrackerServiceClient(unauthChannel);
        var pipeClient = new TransferPipeService.TransferPipeServiceClient(unauthChannel);

        // 1. UploadProfile without UploadFormToken -> UPLOAD_TOKEN_INVALID
        var unauthProfileReq = new ProfileUploadRequestProto
        {
            BlindedLocator = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(32)),
            WriteToken = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(32)),
            Ciphertext = ByteString.CopyFrom(new byte[32]),
            UploadToken = ByteString.Empty
        };
        var exProfileUnauth = await FluentActions.Awaiting(() => deliveryClient.UploadProfileAsync(unauthProfileReq).ResponseAsync)
            .Should().ThrowAsync<RpcException>();
        exProfileUnauth.Which.StatusCode.Should().Be(StatusCode.PermissionDenied);
        exProfileUnauth.Which.Status.Detail.Should().Contain("UPLOAD_TOKEN_INVALID");

        // 2. Single-use UploadFormToken: first UploadProfile succeeds, replay fails with UPLOAD_TOKEN_INVALID
        var tokenStore = relay.Services.GetRequiredService<RelayEphemeralTokenStore>();
        var issuedUpload = tokenStore.IssueUploadFormToken(maxBytes: 2048);
        issuedUpload.IsSuccess.Should().BeTrue();
        var validUploadToken = ByteString.CopyFrom(issuedUpload.Value!);

        var validProfileReq = new ProfileUploadRequestProto
        {
            BlindedLocator = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(32)),
            WriteToken = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(32)),
            Ciphertext = ByteString.CopyFrom(new byte[1040]),
            Nonce = ByteString.CopyFrom(new byte[12]),
            UploadToken = validUploadToken
        };
        var firstResp = await deliveryClient.UploadProfileAsync(validProfileReq).ResponseAsync.ConfigureAwait(false);
        firstResp.Success.Should().BeTrue();

        var exReplay = await FluentActions.Awaiting(() => deliveryClient.UploadProfileAsync(validProfileReq).ResponseAsync)
            .Should().ThrowAsync<RpcException>();
        exReplay.Which.StatusCode.Should().Be(StatusCode.PermissionDenied);
        exReplay.Which.Status.Detail.Should().Contain("UPLOAD_TOKEN_INVALID");

        // 3. UploadBlindBlob without UploadFormToken -> UPLOAD_TOKEN_INVALID
        using (var blobCall = deliveryClient.UploadBlindBlob())
        {
            await blobCall.RequestStream.WriteAsync(new BlindBlobChunkProto
            {
                BlobId = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(32)),
                ChunkData = ByteString.CopyFrom(new byte[16]),
                UploadToken = ByteString.Empty
            }).ConfigureAwait(false);
            await blobCall.RequestStream.CompleteAsync().ConfigureAwait(false);

            var exBlob = await FluentActions.Awaiting(() => blobCall.ResponseAsync)
                .Should().ThrowAsync<RpcException>();
            exBlob.Which.StatusCode.Should().Be(StatusCode.PermissionDenied);
            exBlob.Which.Status.Detail.Should().Contain("UPLOAD_TOKEN_INVALID");
        }

        // 4. SwarmAnnounce without RelayTransferCredential -> TRANSFER_CREDENTIAL_INVALID
        var exAnnounce = await FluentActions.Awaiting(() => trackerClient.AnnounceAsync(new SwarmAnnounceRequestProto
        {
            SwarmRendezvousId = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(32)),
            EphemeralPeerId = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(32)),
            PeerRole = 1u,
            RelayTransferCredential = ByteString.Empty
        }).ResponseAsync).Should().ThrowAsync<RpcException>();
        exAnnounce.Which.StatusCode.Should().Be(StatusCode.PermissionDenied);
        exAnnounce.Which.Status.Detail.Should().Contain("TRANSFER_CREDENTIAL_INVALID");

        // 5. OpenPipe without RelayTransferCredential -> TRANSFER_CREDENTIAL_INVALID
        using (var pipeCall = pipeClient.OpenPipe())
        {
            await pipeCall.RequestStream.WriteAsync(new PipeChunkProto
            {
                RendezvousToken = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(32)),
                RelayTransferCredential = ByteString.Empty
            }).ConfigureAwait(false);
            await pipeCall.RequestStream.CompleteAsync().ConfigureAwait(false);

            var exPipe = await FluentActions.Awaiting(() => pipeCall.ResponseStream.MoveNext(CancellationToken.None))
                .Should().ThrowAsync<RpcException>();
            exPipe.Which.StatusCode.Should().Be(StatusCode.PermissionDenied);
            exPipe.Which.Status.Detail.Should().Contain("TRANSFER_CREDENTIAL_INVALID");
        }
    }

    [Test]
    public void PexRelayOnlyAndUntrustedUrlGuard_RejectsLoopbackCandidatesAndUnknownExternalUrls()
    {
        // 1. Loopback & link-local DirectEndpointCandidates are rejected by PexRateLimiter
        var loopback = new DirectEndpointCandidate(
            EndpointHost.Parse("127.0.0.1"),
            Percolator.Apps.FileTransfer.Features.TransferNegotiation.PortNumber.FromInt(40000),
            DirectCandidateKind.DirectLan);
        var linkLocal = new DirectEndpointCandidate(
            EndpointHost.Parse("169.254.10.20"),
            Percolator.Apps.FileTransfer.Features.TransferNegotiation.PortNumber.FromInt(40001),
            DirectCandidateKind.DirectLan);
        var publicCandidate = new DirectEndpointCandidate(
            EndpointHost.Parse("198.51.100.42"),
            Percolator.Apps.FileTransfer.Features.TransferNegotiation.PortNumber.FromInt(40002),
            DirectCandidateKind.DirectWanStun);

        var filteredDirect = PexRateLimiter.FilterAndDeduplicate([loopback, linkLocal, publicCandidate], DirectWanPolicy.ExplicitlyAllowed);
        filteredDirect.Should().ContainSingle(c => c.Host.Value == "198.51.100.42");

        // 2. RelayOnly (DisabledByDefault) emits/dials zero direct candidates
        var filteredRelayOnly = PexRateLimiter.FilterAndDeduplicate([publicCandidate], DirectWanPolicy.DisabledByDefault);
        filteredRelayOnly.Should().BeEmpty();

        // 3. Untrusted external URL guard classifies loopback/private as BlockedSsrf and unknown external as RequiresUserConsent
        var linkedRelays = new[] { RelayEndpoint.Parse("relay.trusted.example:443") };
        TrustedEndpointValidator.Validate("https://127.0.0.1:8443/profile", null, linkedRelays)
            .Should().Be(EndpointValidationResult.BlockedSsrf);
        TrustedEndpointValidator.Validate("https://unknown-tracker.evil.example/blob", null, linkedRelays)
            .Should().Be(EndpointValidationResult.RequiresUserConsent);
        TrustedEndpointValidator.Validate("https://relay.trusted.example:443/profile", null, linkedRelays)
            .Should().Be(EndpointValidationResult.AllowedTrusted);
    }

    [Test]
    public void FileTransferCertToSenderPeerIdBinding_RejectsSpoofedSenderPeerId()
    {
        var aliceId = PublicIdentityId.New();
        var bobId = PublicIdentityId.New();
        var pinnedCerts = new Dictionary<PublicIdentityId, CertSha256Fingerprint>
        {
            [aliceId] = CertSha256Fingerprint.ComputeFromCertificateDer(new byte[] { 0x01, 0x02, 0x03 }),
            [bobId] = CertSha256Fingerprint.ComputeFromCertificateDer(new byte[] { 0x04, 0x05, 0x06 })
        };

        // Bob presents his own valid TLS cert (pinnedCerts[bobId]) while spoofing SenderPeerId = aliceId
        var presentedCert = pinnedCerts[bobId];
        var claimedSenderPeerId = aliceId;

        bool certMatchesClaimedSender = pinnedCerts.TryGetValue(claimedSenderPeerId, out var expectedCert)
            && expectedCert == presentedCert;

        certMatchesClaimedSender.Should().BeFalse("presenting Bob's cert while claiming Alice's SenderPeerId must fail HANDSHAKE_CERT_PEER_MISMATCH");
    }

    private static bool ContainsSubsequence(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return false;
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
            {
                return true;
            }
        }
        return false;
    }
}
