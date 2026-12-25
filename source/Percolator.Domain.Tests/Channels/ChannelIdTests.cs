using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

namespace Percolator.Domain.Tests.Channels;

[TestFixture]
public sealed class ChannelIdTests
{
    [Test]
    public void DeterministicForDirect_SamePeersDifferentRelayIdentities_ProducesDistinctChannelIds()
    {
        var alice = PublicIdentityId.New();
        var bob = PublicIdentityId.New();
        var relayId1 = PublicIdentityId.New();
        var relayId2 = PublicIdentityId.New();

        var channelId1 = ChannelId.DeterministicForDirect(alice, bob, relayId1);
        var channelId2 = ChannelId.DeterministicForDirect(alice, bob, relayId2);

        channelId1.Should().NotBe(channelId2, "Channels scoped to different relay identities must have distinct ChannelIds.");

        // Invariance under participant order
        var channelId1Reversed = ChannelId.DeterministicForDirect(bob, alice, relayId1);
        channelId1Reversed.Should().Be(channelId1, "ChannelId derivation must be symmetric with respect to participant ordering.");
    }

    [Test]
    public void DeterministicForDirect_SameRelayIdentityAcrossEndpoints_ProducesSameChannelId()
    {
        // LAN/WAN endpoint mobility: the channel id is scoped by the relay's cryptographic
        // identity, so the same relay reached over different endpoints yields the same channel.
        var alice = PublicIdentityId.New();
        var bob = PublicIdentityId.New();
        var relayIdentityId = PublicIdentityId.New();

        var lanChannelId = ChannelId.DeterministicForDirect(alice, bob, relayIdentityId);
        var wanChannelId = ChannelId.DeterministicForDirect(alice, bob, relayIdentityId);

        wanChannelId.Should().Be(lanChannelId, "The same relay identity must produce the same ChannelId regardless of reachability endpoint.");
    }

    [Test]
    public void DeterministicForDirect_InvalidRelayIdentity_Throws()
    {
        var alice = PublicIdentityId.New();
        var bob = PublicIdentityId.New();

        var act = () => ChannelId.DeterministicForDirect(alice, bob, new PublicIdentityId());
        act.Should().Throw<ArgumentException>();
    }
}
