namespace Percolator.Infrastructure.Tests.Transport;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class InMemoryAuthenticatedMemberRateLimiterTests
{
    private MutableClock _clock = null!;

    [SetUp]
    public void SetUp()
    {
        _clock = new MutableClock(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task TryConsume_OverLimit_IncrementsRateLimitedDropCount()
    {
        var limiter = new InMemoryAuthenticatedMemberRateLimiter(
            new AuthenticatedMemberRateLimiterOptions { MaxRequestsPerMinute = 1 }, _clock);
        var member = PublicIdentityId.New();

        (await limiter.TryConsumeAsync(member, "mailbox.drain")).Should().BeTrue();
        (await limiter.TryConsumeAsync(member, "mailbox.drain")).Should().BeFalse();
        (await limiter.TryConsumeAsync(member, "mailbox.drain")).Should().BeFalse();

        limiter.RateLimitedDropCount.Should().Be(2L);
    }

    [Test]
    public async Task TryConsume_AfterWindowExpiry_AcceptsWithoutCountingDrop()
    {
        var window = TimeSpan.FromMinutes(1);
        var limiter = new InMemoryAuthenticatedMemberRateLimiter(
            new AuthenticatedMemberRateLimiterOptions { MaxRequestsPerMinute = 1, Window = window }, _clock);
        var member = PublicIdentityId.New();

        (await limiter.TryConsumeAsync(member, "mailbox.drain")).Should().BeTrue();

        _clock.Advance(window + TimeSpan.FromSeconds(1));

        (await limiter.TryConsumeAsync(member, "mailbox.drain")).Should().BeTrue();
        limiter.RateLimitedDropCount.Should().Be(0L);
    }

    private sealed class MutableClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; private set; }
        public MutableClock(DateTimeOffset initial) => UtcNow = initial;
        public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);
    }
}
