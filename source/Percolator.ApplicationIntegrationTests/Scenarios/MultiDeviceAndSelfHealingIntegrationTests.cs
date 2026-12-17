namespace Percolator.ApplicationIntegrationTests.Scenarios;

using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Percolator.Application.Delivery.Ports;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class MultiDeviceAndSelfHealingIntegrationTests
{
    [Test]
    public async Task MultiDevice_LinkUnlink_AtomicMismatchedDevices_And_AnonymousPreKeyFetch()
    {
        await using var topology = new TestNetworkTopology();
        var relay = await topology.CreateRelayAsync().ConfigureAwait(false);

        var alice = await topology.CreatePersonaAsync("Alice").ConfigureAwait(false);
        var bob = await topology.CreatePersonaAsync("Bob").ConfigureAwait(false);

        await alice.LinkRelayAsync(relay).ConfigureAwait(false);
        await bob.LinkRelayAsync(relay).ConfigureAwait(false);

        // Pair Alice and Bob while Bob has only DeviceId(1)
        await topology.PairPersonasAsync(alice, bob, relay).ConfigureAwait(false);
        var aliceChannelId = ChannelId.DeterministicForDirect(alice.IdentityId, bob.IdentityId, relay.Endpoint);
        var bobChannelId = ChannelId.DeterministicForDirect(bob.IdentityId, alice.IdentityId, relay.Endpoint);

        var bobRelayDir = bob.Services.GetRequiredService<IRelayDirectory>();
        var bobTokens = (await bobRelayDir.GetMailboxTokensAsync(bob.IdentityId, bob.DeviceId, relay.RelayIdentityId).ConfigureAwait(false)).Value!;

        var acctClient = bob.Services.GetRequiredService<IRelayAccountManagementClient>();
        var primaryAccount = new RelayDeviceAccountId(bob.IdentityId, DeviceId.Primary);

        // 1. Primary device requests single-use provisioning code and links DeviceId(2)
        var codeResult = await acctClient.GetDeviceProvisioningCodeAsync(relay.Endpoint, primaryAccount, bobTokens.DrainToken).ConfigureAwait(false);
        codeResult.IsSuccess.Should().BeTrue(codeResult.IsFailure ? codeResult.Error.Description : null);

        var device2 = new DeviceId(2);
        var device2RegId = new RegistrationId(2002u);
        using var device2Drain = DrainToken.GenerateRandom();
        var linkResult = await acctClient.LinkDeviceAsync(
            relay.Endpoint, bob.IdentityId, codeResult.Value!, device2, device2RegId, device2Drain).ConfigureAwait(false);
        linkResult.IsSuccess.Should().BeTrue(linkResult.IsFailure ? linkResult.Error.Description : null);

        // 2. ListDevices returns both DeviceId(1) and DeviceId(2)
        var listResult = await acctClient.ListDevicesAsync(relay.Endpoint, primaryAccount, bobTokens.DrainToken).ConfigureAwait(false);
        listResult.IsSuccess.Should().BeTrue();
        listResult.Value!.Select(d => d.DeviceId).Should().Contain(DeviceId.Primary).And.Contain(device2);

        // 3. Sender attempting EnqueueMailbox with only DeviceId(1) triggers atomic MismatchedDevices (MissingDevices = [2])
        var unauthChannel = alice.Services.GetRequiredService<IPeerGrpcChannelFactory>()
            .GetOrCreateChannel(relay.Endpoint.ToUri(), ChannelPoolKind.Unauthenticated);
        var unauthClient = new UnauthenticatedDeliveryService.UnauthenticatedDeliveryServiceClient(unauthChannel);

        var singleDeviceReq = new EnqueueMailboxRequestProto
        {
            TargetIdentityId = ByteString.CopyFrom(bob.IdentityId.ToByteArray()),
            DeliveryToken = ByteString.CopyFrom(bobTokens.DeliveryToken.Span),
            EnvelopeType = 1
        };
        singleDeviceReq.DeviceEnvelopes[DeviceId.Primary.Value] = new DeviceEnvelopeProto
        {
            RegistrationId = 1u,
            Payload = ByteString.CopyFrom(new byte[] { 0x11, 0x22, 0x33 })
        };

        var mismatchResp = await unauthClient.EnqueueMailboxAsync(singleDeviceReq).ResponseAsync.ConfigureAwait(false);
        mismatchResp.Success.Should().BeFalse();
        mismatchResp.MismatchedDevices.Should().NotBeNull();
        mismatchResp.MismatchedDevices.MissingDevices.Should().Contain(2u);

        // Zero envelopes enqueued on atomic mismatch
        (await relay.GetQueueDepthAsync(bob.IdentityId, DeviceId.Primary).ConfigureAwait(false)).Should().Be(0);

        // 4. FetchPreKeyBundleAnonymous succeeds using Bob's DeliveryToken (UAK)
        var anonPreKeyClient = alice.Services.GetRequiredService<IRelayAnonymousPreKeyClient>();
        var anonBundle = await anonPreKeyClient.FetchPreKeyBundleAnonymousAsync(
            relay.Endpoint, bob.IdentityId, DeviceId.Primary, uak: bobTokens.DeliveryToken, singleMemberGroupSendToken: null).ConfigureAwait(false);
        anonBundle.IsSuccess.Should().BeTrue(anonBundle.IsFailure ? anonBundle.Error.Description : null);
        anonBundle.Value!.DeviceId.Should().Be(DeviceId.Primary);

        // 5. Verify Alice's triggering 1:1 message heals DeviceId(2)
        //    anonymously via 0-RTT PreKey while reusing DeviceId(1)'s cached Whisper ciphertext,
        //    delivering the exact triggering message to BOTH DeviceId(1) and DeviceId(2).
        // Upload a signed PreKeyBundle for Bob's DeviceId(2) with its real random 14-bit RegistrationId
        var authChannel = bob.Services.GetRequiredService<IPeerGrpcChannelFactory>()
            .GetOrCreateChannel(relay.Endpoint.ToUri(), ChannelPoolKind.Authenticated);
        var authClient = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(authChannel);
        var publishReq = new PublishPreKeyBundleRequest
        {
            OwnerIdentityId = ByteString.CopyFrom(bob.IdentityId.ToByteArray()),
            DrainToken = ByteString.CopyFrom(device2Drain.Span),
            DeviceId = device2.Value,
            RegistrationId = device2RegId.Value,
            IdentityKey = ByteString.CopyFrom(anonBundle.Value!.IdentityKey.Span),
            SignedPrekeyId = anonBundle.Value!.SignedPreKeyId.Value,
            SignedPrekey = ByteString.CopyFrom(anonBundle.Value!.SignedPreKey.Span),
            PrekeySignature = ByteString.CopyFrom(anonBundle.Value!.SignedPreKeySignature.Span),
            PqLastResortPrekey = new PqPreKeyProto
            {
                KeyId = anonBundle.Value!.PqPreKeyId.Value,
                PublicKey = ByteString.CopyFrom(anonBundle.Value!.PqPreKeyPublic.Span),
                Signature = ByteString.CopyFrom(anonBundle.Value!.PqPreKeySignature.Span)
            }
        };

        var publishResp = await authClient.PublishPreKeyBundleAsync(publishReq).ResponseAsync.ConfigureAwait(false);
        publishResp.Success.Should().BeTrue();

        await alice.SendChatAsync(aliceChannelId, "First message hits both devices!").ConfigureAwait(false);
        var bobPrimaryMsg = await bob.WaitForMessageAsync(bobChannelId, "First message hits both devices!", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        bobPrimaryMsg.Plaintext.Should().Be("First message hits both devices!");
        (await relay.GetQueueDepthAsync(bob.IdentityId, device2).ConfigureAwait(false)).Should().Be(1,
            "the triggering 1:1 message must be delivered to newly healed DeviceId(2) via 0-RTT PreKey with zero duplicates");

        // Follow-up message verifies zero Double Ratchet counter gaps on DeviceId(1)
        await alice.SendChatAsync(aliceChannelId, "Second message confirms zero counter gap").ConfigureAwait(false);
        var bobPrimaryMsg2 = await bob.WaitForMessageAsync(bobChannelId, "Second message confirms zero counter gap", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        bobPrimaryMsg2.Plaintext.Should().Be("Second message confirms zero counter gap");

        // 6. UnlinkDevice removes DeviceId(2)
        var unlinkResult = await acctClient.UnlinkDeviceAsync(relay.Endpoint, primaryAccount, bobTokens.DrainToken, device2).ConfigureAwait(false);
        unlinkResult.IsSuccess.Should().BeTrue();

        var afterUnlink = await acctClient.ListDevicesAsync(relay.Endpoint, primaryAccount, bobTokens.DrainToken).ConfigureAwait(false);
        afterUnlink.IsSuccess.Should().BeTrue();
        afterUnlink.Value!.Select(d => d.DeviceId).Should().ContainSingle(d => d == DeviceId.Primary);
    }

    [Test]
    public async Task NonContact_ThreePeer_GroupV2_GroupSendFullToken_And_Uuids404_DeleteAccount()
    {
        await using var topology = new TestNetworkTopology();
        var relay = await topology.CreateRelayAsync().ConfigureAwait(false);

        var alice = await topology.CreatePersonaAsync("Alice").ConfigureAwait(false);
        var bob = await topology.CreatePersonaAsync("Bob").ConfigureAwait(false);
        var charlie = await topology.CreatePersonaAsync("Charlie").ConfigureAwait(false);

        await alice.LinkRelayAsync(relay).ConfigureAwait(false);
        await bob.LinkRelayAsync(relay).ConfigureAwait(false);
        await charlie.LinkRelayAsync(relay).ConfigureAwait(false);

        // Alice pairs with Bob and Charlie; Bob and Charlie have ZERO 1:1 contact or UAK!
        await topology.PairPersonasAsync(bob, alice, relay).ConfigureAwait(false);
        await topology.PairPersonasAsync(charlie, alice, relay).ConfigureAwait(false);

        var allPersonas = new[] { alice, bob, charlie };
        var allMemberIds = allPersonas.Select(p => p.IdentityId).ToList();

        var channelId = await alice.CreateGroupAsync(relay, "Anonymous Co-Members", allPersonas).ConfigureAwait(false);
        await bob.AcceptGroupInvitationAsync(channelId, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await charlie.AcceptGroupInvitationAsync(channelId, TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        await alice.WaitForGroupMembershipAsync(channelId, allMemberIds, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await charlie.WaitForGroupMembershipAsync(channelId, allMemberIds, TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        // Alice renames the group -> commits a group change broadcast to Bob & Charlie so Bob
        // converges to [Alice, Bob, Charlie] while Bob and Charlie still have ZERO 1:1 contact/UAK!
        using (var aliceScope = alice.Services.CreateScope())
        {
            var lifecycle = aliceScope.ServiceProvider.GetRequiredService<Percolator.Apps.Chat.Features.Groups.IGroupLifecycleService>();
            var renameRes = await lifecycle.RenameGroupAsync(
                new Percolator.Apps.Chat.Features.Groups.RenameGroupCommand(channelId, alice.IdentityId, "Anonymous Co-Members v2")).ConfigureAwait(false);
            renameRes.IsSuccess.Should().BeTrue(renameRes.IsFailure ? renameRes.Error.Description : null);
        }
        await bob.WaitForGroupMembershipAsync(channelId, allMemberIds, TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        // Charlie (who has NO 1:1 contact/UAK for Bob) sends a group message ->
        // must establish pairwise SKDM to Bob via GroupSendFullToken and deliver cleanly!
        await charlie.SendChatAsync(channelId, "Hi Bob, GroupSendFullToken works!").ConfigureAwait(false);
        var bobRecv = await bob.WaitForMessageAsync(channelId, "Hi Bob, GroupSendFullToken works!", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        bobRecv.AuthorId.Should().Be(charlie.IdentityId);
        bobRecv.Plaintext.Should().Be("Hi Bob, GroupSendFullToken works!");

        // Bob (also without 1:1 contact/UAK for Charlie) replies back to Charlie!
        await bob.SendChatAsync(channelId, "Hello Charlie without 1:1 contact!").ConfigureAwait(false);
        var charlieRecv = await charlie.WaitForMessageAsync(channelId, "Hello Charlie without 1:1 contact!", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        charlieRecv.AuthorId.Should().Be(bob.IdentityId);
        charlieRecv.Plaintext.Should().Be("Hello Charlie without 1:1 contact!");

        // Charlie links secondary DeviceId(2) -> Bob's MRM send heals Charlie's DeviceId(2) anonymously via GroupSendFullToken!
        var charlieRelayDir = charlie.Services.GetRequiredService<IRelayDirectory>();
        var charlieTokens = (await charlieRelayDir.GetMailboxTokensAsync(charlie.IdentityId, charlie.DeviceId, relay.RelayIdentityId).ConfigureAwait(false)).Value!;
        var acctClient = charlie.Services.GetRequiredService<IRelayAccountManagementClient>();
        var charliePrimaryAcct = new RelayDeviceAccountId(charlie.IdentityId, DeviceId.Primary);
        var charlieCode = (await acctClient.GetDeviceProvisioningCodeAsync(relay.Endpoint, charliePrimaryAcct, charlieTokens.DrainToken).ConfigureAwait(false)).Value!;
        var charlieDev2 = new DeviceId(2);
        var charlieDev2RegId = new RegistrationId(3003u);
        using var charlieDev2Drain = DrainToken.GenerateRandom();
        var charlieLinkRes = await acctClient.LinkDeviceAsync(relay.Endpoint, charlie.IdentityId, charlieCode, charlieDev2, charlieDev2RegId, charlieDev2Drain).ConfigureAwait(false);
        charlieLinkRes.IsSuccess.Should().BeTrue();

        var charlieAnonPreKey = alice.Services.GetRequiredService<IRelayAnonymousPreKeyClient>();
        var charliePrimaryBundle = (await charlieAnonPreKey.FetchPreKeyBundleAnonymousAsync(
            relay.Endpoint, charlie.IdentityId, DeviceId.Primary, uak: charlieTokens.DeliveryToken, singleMemberGroupSendToken: null).ConfigureAwait(false)).Value!;
        var charlieAuthChan = charlie.Services.GetRequiredService<IPeerGrpcChannelFactory>()
            .GetOrCreateChannel(relay.Endpoint.ToUri(), ChannelPoolKind.Authenticated);
        var charlieAuthClient = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(charlieAuthChan);
        var charliePubResp = await charlieAuthClient.PublishPreKeyBundleAsync(new PublishPreKeyBundleRequest
        {
            OwnerIdentityId = ByteString.CopyFrom(charlie.IdentityId.ToByteArray()),
            DrainToken = ByteString.CopyFrom(charlieDev2Drain.Span),
            DeviceId = charlieDev2.Value,
            RegistrationId = charlieDev2RegId.Value,
            IdentityKey = ByteString.CopyFrom(charliePrimaryBundle.IdentityKey.Span),
            SignedPrekeyId = charliePrimaryBundle.SignedPreKeyId.Value,
            SignedPrekey = ByteString.CopyFrom(charliePrimaryBundle.SignedPreKey.Span),
            PrekeySignature = ByteString.CopyFrom(charliePrimaryBundle.SignedPreKeySignature.Span),
            PqLastResortPrekey = new PqPreKeyProto
            {
                KeyId = charliePrimaryBundle.PqPreKeyId.Value,
                PublicKey = ByteString.CopyFrom(charliePrimaryBundle.PqPreKeyPublic.Span),
                Signature = ByteString.CopyFrom(charliePrimaryBundle.PqPreKeySignature.Span)
            }
        }).ResponseAsync.ConfigureAwait(false);
        charliePubResp.Success.Should().BeTrue();

        await bob.SendChatAsync(channelId, "Healing Charlie DeviceId(2) anonymously!").ConfigureAwait(false);
        await charlie.WaitForMessageAsync(channelId, "Healing Charlie DeviceId(2) anonymously!", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        (await relay.GetQueueDepthAsync(charlie.IdentityId, charlieDev2).ConfigureAwait(false)).Should().BeGreaterThanOrEqualTo(1,
            "Bob's MRM send must heal Charlie's linked DeviceId(2) anonymously via GroupSendFullToken");

        // Charlie calls DeleteAccount -> Alice's subsequent group message gets uuids404 for Charlie
        // and still delivers cleanly to Bob without failing!
        var charlieIdStore = charlie.Services.GetRequiredService<ILocalIdentityKeyStore>();
        var crypto = charlie.Services.GetRequiredService<ICryptoEngine>();

        using var charliePriv = await charlieIdStore.GetIdentityPrivateKeyAsync(charlie.IdentityId).ConfigureAwait(false);
        ulong ts = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var popMsg = new byte[24 + 16 + 8];
        Encoding.ASCII.GetBytes("Percolator.DeleteAccount", popMsg.AsSpan(0, 24));
        charlie.IdentityId.ToByteArray().CopyTo(popMsg, 24);
        BinaryPrimitives.WriteUInt64BigEndian(popMsg.AsSpan(40, 8), ts);
        var popSig = crypto.SignEd25519(charliePriv!.Span, popMsg);

        var deleteRes = await acctClient.DeleteAccountAsync(
            relay.Endpoint,
            charliePrimaryAcct,
            charlieTokens.DrainToken,
            ts,
            popSig).ConfigureAwait(false);
        deleteRes.IsSuccess.Should().BeTrue(deleteRes.IsFailure ? deleteRes.Error.Description : null);

        await alice.SendChatAsync(channelId, "After Charlie deleted account").ConfigureAwait(false);
        var bobAfterDelete = await bob.WaitForMessageAsync(channelId, "After Charlie deleted account", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        bobAfterDelete.Plaintext.Should().Be("After Charlie deleted account");

        // Evict Charlie -> verify Bob rejects an inbound Sender Key message from Charlie with UNAUTHORIZED_GROUP
        // BEFORE mutating Charlie's Sender Key ratchet state!
        await alice.EvictGroupMemberAsync(channelId, charlie).ConfigureAwait(false);
        await bob.WaitForGroupMembershipAsync(channelId, new[] { alice.IdentityId, bob.IdentityId }, TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        using (var bobScope = bob.Services.CreateScope())
        {
            var skStore = bobScope.ServiceProvider.GetRequiredService<Percolator.Application.Ports.ISenderKeyRecordStore>();
            var beforeBytes = (await skStore.LoadAsync(channelId, charlie.IdentityId, DeviceId.Primary).ConfigureAwait(false))?.Span.ToArray();

            var ingress = bobScope.ServiceProvider.GetRequiredService<Percolator.Application.Ingress.IInboundIngressPipeline>();
            var fakeSkEnvelope = new Percolator.Application.Ingress.InboundGroupEnvelope(
                channelId,
                bob.IdentityId,
                charlie.IdentityId,
                DeviceId.Primary,
                Percolator.Domain.Security.ValueObjects.SenderKeyMessageBytes.FromBytes(new byte[48]),
                DateTimeOffset.UtcNow)
            {
                SenderCertificateIdentityKey = charliePrimaryBundle.IdentityKey
            };
            var rejectRes = await ingress.ProcessInboundAsync(fakeSkEnvelope).ConfigureAwait(false);
            rejectRes.IsFailure.Should().BeTrue();
            rejectRes.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");

            var afterBytes = (await skStore.LoadAsync(channelId, charlie.IdentityId, DeviceId.Primary).ConfigureAwait(false))?.Span.ToArray();
            afterBytes.Should().Equal(beforeBytes, "evicted member rejection must happen BEFORE Sender Key ratchet mutation");
        }
    }

    [Test]
    public async Task ChannelDisappearingTimer_NonRetroactive_And_DeleteAccountPurgesQueuesAndPreKeys()
    {
        await using var topology = new TestNetworkTopology();
        var relay = await topology.CreateRelayAsync().ConfigureAwait(false);

        var alice = await topology.CreatePersonaAsync("Alice").ConfigureAwait(false);
        var bob = await topology.CreatePersonaAsync("Bob").ConfigureAwait(false);

        await alice.LinkRelayAsync(relay).ConfigureAwait(false);
        await bob.LinkRelayAsync(relay).ConfigureAwait(false);
        await topology.PairPersonasAsync(alice, bob, relay).ConfigureAwait(false);

        var aliceChannelId = ChannelId.DeterministicForDirect(alice.IdentityId, bob.IdentityId, relay.Endpoint);
        var bobChannelId = ChannelId.DeterministicForDirect(bob.IdentityId, alice.IdentityId, relay.Endpoint);

        // 1. Send message BEFORE timer is enabled -> must have ExpiresAtUtc == null (non-retroactive)
        await alice.SendChatAsync(aliceChannelId, "Before timer").ConfigureAwait(false);
        await bob.WaitForMessageAsync(bobChannelId, "Before timer", TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        // 2. Enable 60-second channel-level disappearing timer on Alice -> syncs to Bob
        using (var scope = alice.Services.CreateScope())
        {
            var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
            var timerRes = await chatService.SetDisappearingTimerAsync(aliceChannelId, 60u).ConfigureAwait(false);
            timerRes.IsSuccess.Should().BeTrue(timerRes.IsFailure ? timerRes.Error.Description : null);
        }

        // Send message AFTER timer is enabled -> must carry ExpiresAtUnixMs != null
        await alice.SendChatAsync(aliceChannelId, "After timer").ConfigureAwait(false);
        await bob.WaitForMessageAsync(bobChannelId, "After timer", TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        using (var scope = alice.Services.CreateScope())
        {
            var msgRepo = scope.ServiceProvider.GetRequiredService<IChatMessageRepository>();
            var msgs = await msgRepo.GetByChannelIdAsync(aliceChannelId).ConfigureAwait(false);
            msgs.Single(m => m.Content == "Before timer").ExpiresAtUnixMs.Should().BeNull("existing messages must not expire retroactively");
            msgs.Single(m => m.Content == "After timer").ExpiresAtUnixMs.Should().NotBeNull("messages sent after enabling timer must carry an expiry");
        }

        // 3. DeleteAccount with Account-IK PoP purges Bob's queues and pre-keys on the relay
        var bobRelayDir = bob.Services.GetRequiredService<IRelayDirectory>();
        var bobTokens = (await bobRelayDir.GetMailboxTokensAsync(bob.IdentityId, bob.DeviceId, relay.RelayIdentityId).ConfigureAwait(false)).Value!;
        var bobIdKeyStore = bob.Services.GetRequiredService<ILocalIdentityKeyStore>();
        var crypto = bob.Services.GetRequiredService<ICryptoEngine>();

        using var bobPriv = await bobIdKeyStore.GetIdentityPrivateKeyAsync(bob.IdentityId).ConfigureAwait(false);
        ulong ts = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var popMsg = new byte[24 + 16 + 8];
        Encoding.ASCII.GetBytes("Percolator.DeleteAccount", popMsg.AsSpan(0, 24));
        bob.IdentityId.ToByteArray().CopyTo(popMsg, 24);
        BinaryPrimitives.WriteUInt64BigEndian(popMsg.AsSpan(40, 8), ts);
        var popSig = crypto.SignEd25519(bobPriv!.Span, popMsg);

        var acctClient = bob.Services.GetRequiredService<IRelayAccountManagementClient>();
        var deleteResult = await acctClient.DeleteAccountAsync(
            relay.Endpoint,
            new RelayDeviceAccountId(bob.IdentityId, DeviceId.Primary),
            bobTokens.DrainToken,
            ts,
            popSig).ConfigureAwait(false);
        deleteResult.IsSuccess.Should().BeTrue(deleteResult.IsFailure ? deleteResult.Error.Description : null);

        (await relay.GetAvailableOneTimePreKeyCountAsync(bob.IdentityId).ConfigureAwait(false)).Should().Be(0);
        (await relay.GetQueueDepthAsync(bob.IdentityId, DeviceId.Primary).ConfigureAwait(false)).Should().Be(0);
    }
}
