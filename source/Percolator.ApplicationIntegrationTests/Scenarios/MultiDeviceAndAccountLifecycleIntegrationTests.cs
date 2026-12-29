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
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class MultiDeviceAndAccountLifecycleIntegrationTests
{
    [TestCase(RelayPersistenceProvider.Sqlite)]
    [TestCase(RelayPersistenceProvider.Postgres)]
    public async Task MultiDevice_Provisioning_ZeroRttPreKeySelfHealing_1To1AndGroupMrm_Unlink_And_DeleteAccountUuids404(
        RelayPersistenceProvider provider)
    {
        var postgresOptions = await TestRelayServerBootstrap.ResolvePostgresOptionsAsync(provider).ConfigureAwait(false);
        await using var topology = new TestNetworkTopology();
        var relay = await topology.CreateRelayAsync(postgresOptions: postgresOptions).ConfigureAwait(false);

        var alice = await topology.Persona("Alice").LinkedTo(relay).BuildAsync().ConfigureAwait(false);
        var bob = await topology.Persona("Bob").LinkedTo(relay).BuildAsync().ConfigureAwait(false);
        var charlie = await topology.Persona("Charlie").LinkedTo(relay).BuildAsync().ConfigureAwait(false);

        var aliceBob = await topology.ConnectViaInviteUrlAsync(alice, bob, relay, syncProfiles: false).ConfigureAwait(false);
        await topology.ConnectViaInviteUrlAsync(alice, charlie, relay, syncProfiles: false).ConfigureAwait(false);
        var group = await topology.CreateGroupScenarioAsync(alice, relay, "MultiDevice Group", [bob, charlie]).ConfigureAwait(false);

        // 1. Primary device requests single-use provisioning code and links DeviceId(2)
        var bobRelayDir = bob.Services.GetRequiredService<IRelayDirectory>();
        var bobTokens = (await bobRelayDir.GetMailboxTokensAsync(bob.IdentityId, bob.DeviceId, relay.RelayIdentityId).ConfigureAwait(false)).Value!;
        var acctClient = bob.Services.GetRequiredService<IRelayAccountManagementClient>();
        var primaryAccount = new RelayDeviceAccountId(bob.IdentityId, DeviceId.Primary);

        var codeResult = await acctClient.GetDeviceProvisioningCodeAsync(relay.Endpoint, primaryAccount, bobTokens.DrainToken).ConfigureAwait(false);
        codeResult.IsSuccess.Should().BeTrue(codeResult.IsFailure ? codeResult.Error.Description : null);

        var device2 = new DeviceId(2);
        var device2RegId = new RegistrationId(2002u);
        using var device2Drain = DrainToken.GenerateRandom();
        var linkResult = await acctClient.LinkDeviceAsync(
            relay.Endpoint, bob.IdentityId, codeResult.Value!, device2, device2RegId, device2Drain).ConfigureAwait(false);
        linkResult.IsSuccess.Should().BeTrue(linkResult.IsFailure ? linkResult.Error.Description : null);

        var listResult = await acctClient.ListDevicesAsync(relay.Endpoint, primaryAccount, bobTokens.DrainToken).ConfigureAwait(false);
        listResult.IsSuccess.Should().BeTrue();
        listResult.Value!.Select(d => d.DeviceId).Should().Contain(DeviceId.Primary).And.Contain(device2);

        // 2. Fetch Bob's primary bundle anonymously via UAK and publish a signed PreKeyBundle for DeviceId(2)
        var anonPreKeyClient = alice.Services.GetRequiredService<IRelayAnonymousPreKeyClient>();
        var anonBundle = await anonPreKeyClient.FetchPreKeyBundleAnonymousAsync(
            relay.Endpoint, bob.IdentityId, DeviceId.Primary, uak: bobTokens.DeliveryToken, singleMemberGroupSendToken: null).ConfigureAwait(false);
        anonBundle.IsSuccess.Should().BeTrue(anonBundle.IsFailure ? anonBundle.Error.Description : null);

        var authChannel = bob.Services.GetRequiredService<IPeerGrpcChannelFactory>()
            .GetOrCreateChannel(relay.Endpoint.ToUri(), ChannelPoolKind.Authenticated);
        var authClient = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(authChannel);
        var publishResp = await authClient.PublishPreKeyBundleAsync(new PublishPreKeyBundleRequest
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
        }).ResponseAsync.ConfigureAwait(false);
        publishResp.Success.Should().BeTrue();

        // 3. 1:1 0-RTT PreKey self-healing delivers triggering message to BOTH DeviceId(1) and DeviceId(2) with zero counter gap
        await aliceBob.SendAndAwaitAsync(alice, "First message heals DeviceId(2)").ConfigureAwait(false);
        (await relay.GetQueueDepthAsync(bob.IdentityId, device2).ConfigureAwait(false))
            .Should().Be(1, "triggering 1:1 message must be delivered to DeviceId(2) via 0-RTT PreKey");

        await aliceBob.SendAndAwaitAsync(alice, "Second message confirms zero counter gap").ConfigureAwait(false);
        (await relay.GetQueueDepthAsync(bob.IdentityId, device2).ConfigureAwait(false)).Should().Be(2);

        // 4. Group V2 MRM (0x23) self-heals DeviceId(2) from non-contact Charlie
        await group.BroadcastAndVerifyAsync(charlie, "Group MRM heals DeviceId(2)").ConfigureAwait(false);
        (await relay.GetQueueDepthAsync(bob.IdentityId, device2).ConfigureAwait(false))
            .Should().BeGreaterThanOrEqualTo(3, "Group V2 MRM must heal and deliver to Bob's DeviceId(2)");

        // 5. UnlinkDevice removes DeviceId(2) cleanly
        var unlinkResult = await acctClient.UnlinkDeviceAsync(relay.Endpoint, primaryAccount, bobTokens.DrainToken, device2).ConfigureAwait(false);
        unlinkResult.IsSuccess.Should().BeTrue();
        var afterUnlink = await acctClient.ListDevicesAsync(relay.Endpoint, primaryAccount, bobTokens.DrainToken).ConfigureAwait(false);
        afterUnlink.Value!.Select(d => d.DeviceId).Should().NotContain(device2);

        // 6. Charlie executes DeleteAccount with Account-IK PoP -> purges queues/PreKeys and group continues cleanly
        var charlieRelayDir = charlie.Services.GetRequiredService<IRelayDirectory>();
        var charlieTokens = (await charlieRelayDir.GetMailboxTokensAsync(charlie.IdentityId, charlie.DeviceId, relay.RelayIdentityId).ConfigureAwait(false)).Value!;
        var charlieIdKeyStore = charlie.Services.GetRequiredService<ILocalIdentityKeyStore>();
        var crypto = charlie.Services.GetRequiredService<ICryptoEngine>();

        using var charliePriv = await charlieIdKeyStore.GetIdentityPrivateKeyAsync(charlie.IdentityId).ConfigureAwait(false);
        ulong ts = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var popMsg = new byte[24 + 16 + 8];
        Encoding.ASCII.GetBytes("Percolator.DeleteAccount", popMsg.AsSpan(0, 24));
        charlie.IdentityId.ToByteArray().CopyTo(popMsg, 24);
        BinaryPrimitives.WriteUInt64BigEndian(popMsg.AsSpan(40, 8), ts);
        var popSig = crypto.SignEd25519(charliePriv!.Span, popMsg);

        var deleteResult = await acctClient.DeleteAccountAsync(
            relay.Endpoint,
            new RelayDeviceAccountId(charlie.IdentityId, DeviceId.Primary),
            charlieTokens.DrainToken,
            ts,
            popSig).ConfigureAwait(false);
        deleteResult.IsSuccess.Should().BeTrue(deleteResult.IsFailure ? deleteResult.Error.Description : null);

        (await relay.GetAvailableOneTimePreKeyCountAsync(charlie.IdentityId).ConfigureAwait(false)).Should().Be(0);
        (await relay.GetQueueDepthAsync(charlie.IdentityId, DeviceId.Primary).ConfigureAwait(false)).Should().Be(0);

        // Subsequent group message still delivers to Bob despite Charlie's unregistered uuids404 account
        await alice.SendChatAsync(group.ChannelId, "After Charlie deleted account").ConfigureAwait(false);
        var bobAfterDelete = await bob.WaitForMessageAsync(group.ChannelId, "After Charlie deleted account", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        bobAfterDelete.Plaintext.Should().Be("After Charlie deleted account");
    }
}
