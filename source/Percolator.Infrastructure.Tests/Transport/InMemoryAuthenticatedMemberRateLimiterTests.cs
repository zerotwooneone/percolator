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

    [Test]
    public async Task TryConsume_ByteCost_DrawsFromTheSameBucket()
    {
        var limiter = new InMemoryAuthenticatedMemberRateLimiter(
            new AuthenticatedMemberRateLimiterOptions { MaxRequestsPerMinute = 100, Window = TimeSpan.FromMinutes(1) },
            _clock);
        var member = PublicIdentityId.New();

        (await limiter.TryConsumeAsync(member, "inbound.bytes", cost: 60)).Should().BeTrue();
        (await limiter.TryConsumeAsync(member, "inbound.bytes", cost: 50)).Should().BeFalse();

        _clock.Advance(TimeSpan.FromSeconds(6)); // ~10 units refilled → 40 + 10 = 50
        (await limiter.TryConsumeAsync(member, "inbound.bytes", cost: 50)).Should().BeTrue();
        (await limiter.TryConsumeAsync(member, "inbound.bytes", cost: 1)).Should().BeFalse();
    }

    [Test]
    public async Task TryConsume_KeyFlood_BoundedByMaxTrackedKeys()
    {
        var limiter = new InMemoryAuthenticatedMemberRateLimiter(
            new AuthenticatedMemberRateLimiterOptions { MaxRequestsPerMinute = 1, MaxTrackedKeys = 4 },
            _clock);

        for (var i = 0; i < 16; i++)
        {
            (await limiter.TryConsumeAsync(PublicIdentityId.New(), "op")).Should().BeTrue();
        }

        // The map never exceeds the bound by more than one in-flight add.
        typeof(InMemoryAuthenticatedMemberRateLimiter)
            .GetField("_buckets", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(limiter).Should().BeAssignableTo<System.Collections.IDictionary>()
            .Which.Count.Should().BeLessThanOrEqualTo(5);
    }

    private sealed class MutableClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; private set; }
        public MutableClock(DateTimeOffset initial) => UtcNow = initial;
        public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);
    }
}
