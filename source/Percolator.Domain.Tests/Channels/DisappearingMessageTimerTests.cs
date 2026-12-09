using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Tests.TestDoubles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Tests.Channels;

[TestFixture]
public class DisappearingMessageTimerTests
{
    private FakeDateTimeProvider _timeProvider = null!;
    private PublicIdentityId _ownerId;
    private PublicIdentityId _peerId;

    [SetUp]
    public void SetUp()
    {
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
        _ownerId = PublicIdentityId.New();
        _peerId = PublicIdentityId.New();
    }

    [TestCase(null, null, true)]
    [TestCase((uint)0, null, true)]
    [TestCase((uint)1, (uint)1, true)]
    [TestCase((uint)2_419_200, (uint)2_419_200, true)]
    [TestCase((uint)2_419_201, null, false)]
    public void DirectChannel_SetDisappearingMessageTimer_EnforcesBoundsAndNormalizesZeroToNull(
        uint? input, uint? expectedTimer, bool expectSuccess)
    {
        var channel = DirectChannel.Create(ChannelId.New(), _ownerId, _peerId, _timeProvider).Value;

        var result = channel.SetDisappearingMessageTimer(input);

        result.IsSuccess.Should().Be(expectSuccess);
        if (expectSuccess)
        {
            channel.DisappearingMessageTimerSeconds.Should().Be(expectedTimer);
        }
        else
        {
            result.Error.Code.Should().Be("INVALID_DISAPPEARING_TIMER");
            channel.DisappearingMessageTimerSeconds.Should().BeNull();
        }
    }

    [TestCase(null, null, true)]
    [TestCase((uint)0, null, true)]
    [TestCase((uint)1, (uint)1, true)]
    [TestCase((uint)2_419_200, (uint)2_419_200, true)]
    [TestCase((uint)2_419_201, null, false)]
    public void GroupChannel_SetDisappearingMessageTimer_EnforcesBoundsAndNormalizesZeroToNull(
        uint? input, uint? expectedTimer, bool expectSuccess)
    {
        var group = GroupChannel.CreateGenesis(ChannelId.New(), _ownerId, "test", _timeProvider).Value;

        var result = group.SetDisappearingMessageTimer(_ownerId, input, _timeProvider);

        result.IsSuccess.Should().Be(expectSuccess);
        if (expectSuccess)
        {
            group.DisappearingMessageTimerSeconds.Should().Be(expectedTimer);
        }
        else
        {
            result.Error.Code.Should().Be("INVALID_DISAPPEARING_TIMER");
            group.DisappearingMessageTimerSeconds.Should().BeNull();
        }
    }

    [Test]
    public void GroupChannel_SetDisappearingMessageTimer_ByNonAdmin_ReturnsUnauthorized()
    {
        var group = GroupChannel.CreateGenesis(ChannelId.New(), _ownerId, "test", _timeProvider).Value;
        var nonMember = PublicIdentityId.New();

        var result = group.SetDisappearingMessageTimer(nonMember, 60, _timeProvider);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_ROLE");
        group.DisappearingMessageTimerSeconds.Should().BeNull();
    }
}
