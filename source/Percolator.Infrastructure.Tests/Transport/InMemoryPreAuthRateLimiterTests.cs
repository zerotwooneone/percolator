namespace Percolator.Infrastructure.Tests.Transport;

using System;
using System.Net;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Common;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class InMemoryPreAuthRateLimiterTests
{
    private MutableClock _clock = null!;

    [SetUp]
    public void SetUp() => _clock = new MutableClock(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

    private InMemoryPreAuthRateLimiter NewLimiter(PreAuthRateLimiterOptions? options = null) =>
        new(options ?? new PreAuthRateLimiterOptions(), _clock);

    [Test]
    public void TryConsume_EnforcesBurstThenRefillsOverTime()
    {
        var limiter = NewLimiter(new PreAuthRateLimiterOptions { IngressBurst = 3, IngressRefillPerMinute = 60 });
        var ip = IPAddress.Parse("203.0.113.10");

        limiter.TryConsume(ip).Should().BeTrue();
        limiter.TryConsume(ip).Should().BeTrue();
        limiter.TryConsume(ip).Should().BeTrue();
        limiter.TryConsume(ip).Should().BeFalse();
        limiter.IngressDropCount.Should().Be(1L);

        // One second later one token refilled.
        _clock.Advance(TimeSpan.FromSeconds(1));
        limiter.TryConsume(ip).Should().BeTrue();
        limiter.TryConsume(ip).Should().BeFalse();
    }

    [Test]
    public void TryConsume_DistinctSources_HaveIndependentBuckets()
    {
        var limiter = NewLimiter(new PreAuthRateLimiterOptions { IngressBurst = 1 });
        limiter.TryConsume(IPAddress.Parse("203.0.113.10")).Should().BeTrue();
        limiter.TryConsume(IPAddress.Parse("203.0.113.11")).Should().BeTrue();
        limiter.TryConsume(IPAddress.Parse("2001:db8::1")).Should().BeTrue();
    }

    [Test]
    public void AuthFailure_ThresholdThrottlesAndWindowExpires()
    {
        var limiter = NewLimiter(new PreAuthRateLimiterOptions
        {
            AuthFailureThreshold = 3,
            AuthFailureWindow = TimeSpan.FromMinutes(5)
        });
        var ip = IPAddress.Parse("203.0.113.10");

        limiter.IsAuthThrottled(ip).Should().BeFalse();
        limiter.RecordAuthFailure(ip);
        limiter.RecordAuthFailure(ip);
        limiter.IsAuthThrottled(ip).Should().BeFalse();
        limiter.RecordAuthFailure(ip);
        limiter.IsAuthThrottled(ip).Should().BeTrue();
        limiter.AuthThrottleCount.Should().Be(1L);

        // A different source is unaffected.
        limiter.IsAuthThrottled(IPAddress.Parse("203.0.113.11")).Should().BeFalse();

        _clock.Advance(TimeSpan.FromMinutes(6));
        limiter.IsAuthThrottled(ip).Should().BeFalse();
    }

    [Test]
    public void BlindingSaltRotation_ResetsBucketsWithoutRetainingSourceState()
    {
        var limiter = NewLimiter(new PreAuthRateLimiterOptions
        {
            IngressBurst = 1,
            BlindingSaltRotation = TimeSpan.FromMinutes(10)
        });
        var ip = IPAddress.Parse("203.0.113.10");

        limiter.TryConsume(ip).Should().BeTrue();
        limiter.TryConsume(ip).Should().BeFalse();

        // Salt rotation re-blinds every address — the old bucket is dead memory and
        // the same source lands on a fresh slot.
        _clock.Advance(TimeSpan.FromMinutes(11));
        limiter.TryConsume(ip).Should().BeTrue();
    }

    private sealed class MutableClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; private set; }
        public MutableClock(DateTimeOffset initial) => UtcNow = initial;
        public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);
    }
}
