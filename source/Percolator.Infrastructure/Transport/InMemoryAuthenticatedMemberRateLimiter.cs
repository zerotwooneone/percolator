namespace Percolator.Infrastructure.Transport;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;

public sealed class AuthenticatedMemberRateLimiterOptions
{
    /// <summary>Bucket capacity in permit units (requests, or bytes for byte-costed operations).</summary>
    public int MaxRequestsPerMinute { get; set; } = 120;

    /// <summary>Time to fully refill a drained bucket.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Upper bound on tracked (member, operation) keys — eviction prefers
    /// stale buckets first, then the least-recently-active key, so a flood of
    /// distinct keys can never grow the map without bound.</summary>
    public int MaxTrackedKeys { get; set; } = 100_000;
}

/// <summary>
/// Per-(member, operation) leaky buckets. <paramref name="cost"/> units support both
/// request-counted operations (cost 1) and byte-budgeted operations (cost = bytes).
/// </summary>
public sealed class InMemoryAuthenticatedMemberRateLimiter : IAuthenticatedMemberRateLimiter
{
    private sealed class Bucket
    {
        public double Tokens;
        public DateTimeOffset LastRefill;
    }

    private readonly AuthenticatedMemberRateLimiterOptions _options;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, Bucket> _buckets = new();
    private long _rateLimitedDropCount;

    public InMemoryAuthenticatedMemberRateLimiter(
        AuthenticatedMemberRateLimiterOptions? options = null,
        IDateTimeProvider? timeProvider = null)
    {
        _options = options ?? new AuthenticatedMemberRateLimiterOptions();
        _timeProvider = timeProvider ?? new Percolator.Infrastructure.Common.SystemDateTimeProvider();
    }

    /// <summary>Requests rejected by the per-member bucket limit (read-only cumulative counter).</summary>
    public long RateLimitedDropCount => Interlocked.Read(ref _rateLimitedDropCount);

    public Task<bool> TryConsumeAsync(
        PublicIdentityId memberIdentityId,
        string operation,
        long cost = 1,
        CancellationToken ct = default)
    {
        var key = $"{memberIdentityId.Value:N}:{operation}";
        var now = _timeProvider.UtcNow;

        var bucket = _buckets.GetOrAdd(key, _ =>
        {
            EnsureMapBound(now);
            return new Bucket { Tokens = _options.MaxRequestsPerMinute, LastRefill = now };
        });

        lock (bucket)
        {
            var refill = (now - bucket.LastRefill).TotalSeconds / _options.Window.TotalSeconds
                * _options.MaxRequestsPerMinute;
            bucket.Tokens = Math.Min(_options.MaxRequestsPerMinute, bucket.Tokens + refill);
            bucket.LastRefill = now;

            if (bucket.Tokens < cost)
            {
                Interlocked.Increment(ref _rateLimitedDropCount);
                return Task.FromResult(false);
            }

            bucket.Tokens -= cost;
            return Task.FromResult(true);
        }
    }

    private void EnsureMapBound(DateTimeOffset now)
    {
        if (_buckets.Count < _options.MaxTrackedKeys)
        {
            return;
        }

        // First pass: drop fully-refilled (idle) buckets; remember the stalest live one.
        string? stalestKey = null;
        var stalestActivity = DateTimeOffset.MaxValue;
        var fullThreshold = _options.MaxRequestsPerMinute - 0.5;
        foreach (var pair in _buckets)
        {
            var bucket = pair.Value;
            DateTimeOffset lastRefill;
            double tokens;
            lock (bucket)
            {
                var refill = (now - bucket.LastRefill).TotalSeconds / _options.Window.TotalSeconds
                    * _options.MaxRequestsPerMinute;
                tokens = Math.Min(_options.MaxRequestsPerMinute, bucket.Tokens + refill);
                lastRefill = bucket.LastRefill;
            }

            if (tokens >= fullThreshold)
            {
                _buckets.TryRemove(pair);
                continue;
            }

            if (lastRefill < stalestActivity)
            {
                stalestActivity = lastRefill;
                stalestKey = pair.Key;
            }
        }

        if (_buckets.Count < _options.MaxTrackedKeys)
        {
            return;
        }

        // Still over: evict the least-recently-active key. Bounded memory wins over
        // per-key fairness under a key-flooding attack.
        if (stalestKey != null)
        {
            _buckets.TryRemove(stalestKey, out _);
        }
        else
        {
            foreach (var pair in _buckets)
            {
                _buckets.TryRemove(pair);
                break;
            }
        }
    }
}
