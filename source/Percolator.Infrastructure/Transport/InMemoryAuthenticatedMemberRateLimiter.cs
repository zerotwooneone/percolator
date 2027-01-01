namespace Percolator.Infrastructure.Transport;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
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
            Refill(bucket, now);

            if (bucket.Tokens < cost)
            {
                Interlocked.Increment(ref _rateLimitedDropCount);
                return Task.FromResult(false);
            }

            bucket.Tokens -= cost;
            return Task.FromResult(true);
        }
    }

    public Task<bool> TryConsumeBatchAsync(
        IReadOnlyDictionary<PublicIdentityId, long> costs,
        string operation,
        CancellationToken ct = default)
    {
        if (costs.Count == 0)
        {
            return Task.FromResult(true);
        }

        var now = _timeProvider.UtcNow;

        // Resolve every bucket up front. Locks are taken in sorted key order so
        // concurrent batches can never deadlock; single-key consumes hold only
        // one bucket lock and are safe.
        var entries = costs
            .Select(kvp =>
            {
                var key = $"{kvp.Key.Value:N}:{operation}";
                var bucket = _buckets.GetOrAdd(key, _ =>
                {
                    EnsureMapBound(now);
                    return new Bucket { Tokens = _options.MaxRequestsPerMinute, LastRefill = now };
                });
                return (bucket, key, cost: kvp.Value);
            })
            .OrderBy(e => e.key, StringComparer.Ordinal)
            .ToArray();

        foreach (var e in entries)
        {
            Monitor.Enter(e.bucket);
        }

        try
        {
            foreach (var e in entries)
            {
                Refill(e.bucket, now);
            }

            if (entries.Any(e => e.bucket.Tokens < e.cost))
            {
                Interlocked.Increment(ref _rateLimitedDropCount);
                return Task.FromResult(false);
            }

            foreach (var e in entries)
            {
                e.bucket.Tokens -= e.cost;
            }

            return Task.FromResult(true);
        }
        finally
        {
            foreach (var e in entries)
            {
                Monitor.Exit(e.bucket);
            }
        }
    }

    private void Refill(Bucket bucket, DateTimeOffset now)
    {
        var refill = (now - bucket.LastRefill).TotalSeconds / _options.Window.TotalSeconds
            * _options.MaxRequestsPerMinute;
        bucket.Tokens = Math.Min(_options.MaxRequestsPerMinute, bucket.Tokens + refill);
        bucket.LastRefill = now;
    }

    private void EnsureMapBound(DateTimeOffset now)
    {
        if (_buckets.Count < _options.MaxTrackedKeys)
        {
            return;
        }

        // Bounded-sample eviction: scanning and locking every bucket is an
        // O(MaxTrackedKeys) lock-storm under key flooding, so sample a fixed slice
        // and evict the stalest bucket found. Iteration order is unspecified but
        // stable enough to be an effective victim selector under flood.
        const int ScanBudget = 256;
        string? stalestKey = null;
        var stalestActivity = DateTimeOffset.MaxValue;
        var scanned = 0;
        foreach (var pair in _buckets)
        {
            if (++scanned > ScanBudget)
            {
                break;
            }

            // Heuristic only — an unlocked/torn LastRefill read just picks a
            // slightly-less-ideal victim; bucket state is never mutated here.
            if (pair.Value.LastRefill < stalestActivity)
            {
                stalestActivity = pair.Value.LastRefill;
                stalestKey = pair.Key;
            }
        }

        if (stalestKey != null)
        {
            _buckets.TryRemove(stalestKey, out _);
        }
    }
}
