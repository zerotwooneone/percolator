namespace Percolator.Infrastructure.Transport;

using System;
using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;

public sealed class PreAuthRateLimiterOptions
{
    /// <summary>Fixed slot-table size for ingress buckets.</summary>
    public int IngressTableSize { get; set; } = 8192;

    /// <summary>Maximum tokens an ingress bucket can hold (burst).</summary>
    public int IngressBurst { get; set; } = 240;

    /// <summary>Tokens refilled into each ingress bucket per minute.</summary>
    public double IngressRefillPerMinute { get; set; } = 240;

    /// <summary>Fixed slot-table size for auth-failure counters.</summary>
    public int AuthFailureTableSize { get; set; } = 8192;

    /// <summary>Failures allowed within <see cref="AuthFailureWindow"/> before throttling.</summary>
    public int AuthFailureThreshold { get; set; } = 20;

    /// <summary>Sliding window over which auth failures accumulate.</summary>
    public TimeSpan AuthFailureWindow { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Rotation period for the HMAC blinding salt — rotating the salt expires
    /// every outstanding bucket naturally, so nothing per-IP persists long-term.</summary>
    public TimeSpan BlindingSaltRotation { get; set; } = TimeSpan.FromHours(1);
}

/// <summary>
/// In-memory Tier-2 pre-auth limiter. Source addresses are blinded via
/// HMAC-SHA256(rotatingBootSalt, ipBytes) and mapped into fixed-size slot tables —
/// no raw IP is retained in RAM, table size never grows, and salt rotation provides
/// natural bucket expiry without pruning loops.
/// </summary>
public sealed class InMemoryPreAuthRateLimiter : IPreAuthRateLimiter, IDisposable
{
    private struct IngressSlot
    {
        public ulong BlindedKey;
        public double Tokens;
        public long LastRefillSecond;
    }

    private struct FailureSlot
    {
        public ulong BlindedKey;
        public int Count;
        public long WindowStartSecond;
    }

    private readonly PreAuthRateLimiterOptions _options;
    private readonly IDateTimeProvider _clock;
    private readonly object _ingressSync = new();
    private readonly object _failureSync = new();
    private readonly IngressSlot[] _ingressSlots;
    private readonly FailureSlot[] _failureSlots;
    private byte[] _blindingSalt = RandomNumberGenerator.GetBytes(32);
    // Retired salt held for one extra epoch before zeroization — a thread that read
    // the previous reference may still be inside the HMAC when rotation swaps it.
    private byte[]? _retiredSalt;
    private long _saltIssuedSecond = -1;
    private long _ingressDropCount;
    private long _authThrottleCount;

    public InMemoryPreAuthRateLimiter(
        PreAuthRateLimiterOptions options,
        IDateTimeProvider clock)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _ingressSlots = new IngressSlot[Math.Max(1, options.IngressTableSize)];
        _failureSlots = new FailureSlot[Math.Max(1, options.AuthFailureTableSize)];
    }

    /// <summary>Source addresses rejected by the ingress bucket (read-only cumulative counter).</summary>
    public long IngressDropCount => Interlocked.Read(ref _ingressDropCount);

    /// <summary>Sources currently rejected at the pre-DB auth gate (read-only cumulative counter).</summary>
    public long AuthThrottleCount => Interlocked.Read(ref _authThrottleCount);

    public bool TryConsume(IPAddress? remoteAddress)
    {
        // A null source address is not a bypass — it maps to one shared sentinel
        // bucket so anonymous/unresolvable callers are still bounded.
        var nowSecond = _clock.UtcNow.ToUnixTimeSeconds();
        var blindedKey = BlindKey(remoteAddress, nowSecond);
        var index = (int)(blindedKey % (ulong)_ingressSlots.Length);
        var refillPerSecond = _options.IngressRefillPerMinute / 60.0;

        lock (_ingressSync)
        {
            ref var slot = ref _ingressSlots[index];
            if (slot.BlindedKey != blindedKey)
            {
                slot = new IngressSlot
                {
                    BlindedKey = blindedKey,
                    Tokens = _options.IngressBurst - 1,
                    LastRefillSecond = nowSecond
                };
                return true;
            }

            var elapsed = nowSecond - slot.LastRefillSecond;
            if (elapsed > 0)
            {
                slot.Tokens = Math.Min(_options.IngressBurst, slot.Tokens + elapsed * refillPerSecond);
                slot.LastRefillSecond = nowSecond;
            }

            if (slot.Tokens < 1.0)
            {
                Interlocked.Increment(ref _ingressDropCount);
                return false;
            }

            slot.Tokens -= 1.0;
            return true;
        }
    }

    public bool IsAuthThrottled(IPAddress? remoteAddress)
    {
        var nowSecond = _clock.UtcNow.ToUnixTimeSeconds();
        var blindedKey = BlindKey(remoteAddress, nowSecond);
        var index = (int)(blindedKey % (ulong)_failureSlots.Length);
        var windowSeconds = (long)_options.AuthFailureWindow.TotalSeconds;

        lock (_failureSync)
        {
            ref var slot = ref _failureSlots[index];
            if (slot.BlindedKey != blindedKey ||
                slot.WindowStartSecond + windowSeconds <= nowSecond)
            {
                return false;
            }

            var throttled = slot.Count >= _options.AuthFailureThreshold;
            if (throttled)
            {
                Interlocked.Increment(ref _authThrottleCount);
            }
            return throttled;
        }
    }

    public void RecordAuthFailure(IPAddress? remoteAddress)
    {
        var nowSecond = _clock.UtcNow.ToUnixTimeSeconds();
        var blindedKey = BlindKey(remoteAddress, nowSecond);
        var index = (int)(blindedKey % (ulong)_failureSlots.Length);
        var windowSeconds = (long)_options.AuthFailureWindow.TotalSeconds;

        lock (_failureSync)
        {
            ref var slot = ref _failureSlots[index];
            if (slot.BlindedKey != blindedKey ||
                slot.WindowStartSecond + windowSeconds <= nowSecond)
            {
                slot = new FailureSlot { BlindedKey = blindedKey, Count = 1, WindowStartSecond = nowSecond };
                return;
            }

            slot.Count++;
        }
    }

    private ulong BlindKey(IPAddress? remoteAddress, long nowSecond)
    {
        var rotationSeconds = Math.Max(60, (long)_options.BlindingSaltRotation.TotalSeconds);
        var currentEpoch = nowSecond / rotationSeconds;
        var saltEpoch = _saltIssuedSecond < 0 ? -1 : _saltIssuedSecond / rotationSeconds;

        if (saltEpoch != currentEpoch)
        {
            lock (_failureSync)
            {
                saltEpoch = _saltIssuedSecond < 0 ? -1 : _saltIssuedSecond / rotationSeconds;
                if (saltEpoch != currentEpoch)
                {
                    var fresh = RandomNumberGenerator.GetBytes(32);
                    var old = Interlocked.Exchange(ref _blindingSalt, fresh);
                    _saltIssuedSecond = nowSecond;

                    // Zeroize only the salt retired two rotations ago — a concurrent
                    // caller may still be HMAC-ing with the just-retired reference.
                    var retired = Interlocked.Exchange(ref _retiredSalt, old);
                    if (retired != null)
                    {
                        CryptographicOperations.ZeroMemory(retired);
                    }
                }
            }
        }

        // Null addresses blind to a fixed sentinel key under the current salt —
        // every unresolvable source shares one bucket instead of bypassing limiting.
        Span<byte> ipBytes = stackalloc byte[16];
        var written = 0;
        if (remoteAddress != null && !remoteAddress.TryWriteBytes(ipBytes, out written))
        {
            return 0;
        }

        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(Volatile.Read(ref _blindingSalt), ipBytes[..written], mac);
        return BinaryPrimitives.ReadUInt64LittleEndian(mac);
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_blindingSalt);
        var retired = Interlocked.Exchange(ref _retiredSalt, null);
        if (retired != null)
        {
            CryptographicOperations.ZeroMemory(retired);
        }
    }
}
