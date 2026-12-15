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

        // 5. UnlinkDevice removes DeviceId(2)
        var unlinkResult = await acctClient.UnlinkDeviceAsync(relay.Endpoint, primaryAccount, bobTokens.DrainToken, device2).ConfigureAwait(false);
        unlinkResult.IsSuccess.Should().BeTrue();

        var afterUnlink = await acctClient.ListDevicesAsync(relay.Endpoint, primaryAccount, bobTokens.DrainToken).ConfigureAwait(false);
        afterUnlink.IsSuccess.Should().BeTrue();
        afterUnlink.Value!.Select(d => d.DeviceId).Should().ContainSingle(d => d == DeviceId.Primary);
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
