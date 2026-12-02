using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Tests.Security;

[TestFixture]
public class SenderKeyDistributionTests
{
    [Test]
    public void SenderKeyChainId_WithValidValue_Constructs()
    {
        var chainId = new SenderKeyChainId(1);
        chainId.Value.Should().Be(1u);

        var max = new SenderKeyChainId(SenderKeyChainId.MaxValue);
        max.Value.Should().Be(0x7FFFFFFFu);
    }

    [Test]
    public void SenderKeyChainId_WithZero_Throws()
    {
        var act = () => new SenderKeyChainId(0);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Test]
    public void SenderKeyChainId_Above31Bits_Throws()
    {
        var act = () => new SenderKeyChainId(0x80000000u);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Test]
    public void SenderKeyChainId_Equality_IsValueBased()
    {
        var a = new SenderKeyChainId(42);
        var b = new SenderKeyChainId(42);

        a.Should().Be(b);
        (a == b).Should().BeTrue();
    }

    [Test]
    public void SenderKeyDistributionRecord_CarriesAllFields()
    {
        var channelId = ChannelId.New();
        var recipient = PublicIdentityId.New();
        var chainId = new SenderKeyChainId(7);
        var distributedAt = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

        var record = new SenderKeyDistributionRecord(
            channelId,
            recipient,
            DeviceId.Primary,
            chainId,
            distributedAt);

        record.ChannelId.Should().Be(channelId);
        record.RecipientIdentityId.Should().Be(recipient);
        record.RecipientDeviceId.Should().Be(DeviceId.Primary);
        record.ChainId.Should().Be(chainId);
        record.DistributedAtUtc.Should().Be(distributedAt);
    }

    [Test]
    public void GroupChangeActionsBytes_RoundTrips()
    {
        var bytes = GroupChangeActionsBytes.FromSpan(new byte[] { 1, 2, 3 });

        bytes.Length.Should().Be(3);
        bytes.Span.ToArray().Should().Equal(new byte[] { 1, 2, 3 });
    }

    [Test]
    public void SignedGroupChangeBytes_RoundTrips()
    {
        var bytes = SignedGroupChangeBytes.FromSpan(new byte[] { 9, 8, 7 });

        bytes.Length.Should().Be(3);
        bytes.Span.ToArray().Should().Equal(new byte[] { 9, 8, 7 });
    }
}
