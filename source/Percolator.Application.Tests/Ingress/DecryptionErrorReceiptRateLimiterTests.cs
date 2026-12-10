using Percolator.Application.Ingress;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Ingress;

[TestFixture]
public sealed class DecryptionErrorReceiptRateLimiterTests
{
    [Test]
    public void TryAcquire_EnforcesSixtySecondTtl_ForPeerAndChannel()
    {
        var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeDateTimeProvider { UtcNow = start };
        var limiter = new DecryptionErrorReceiptRateLimiter(timeProvider);
        var peerId = PublicIdentityId.New();
        var channelId = ChannelId.New();

        Assert.That(limiter.TryAcquire(peerId, channelId), Is.True);
        Assert.That(limiter.TryAcquire(peerId, channelId), Is.False);

        timeProvider.UtcNow = start.AddSeconds(59).AddMilliseconds(999);
        Assert.That(limiter.TryAcquire(peerId, channelId), Is.False);

        timeProvider.UtcNow = start.AddSeconds(60);
        Assert.That(limiter.TryAcquire(peerId, channelId), Is.True);
    }
}
