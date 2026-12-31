// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Common.Collections;

using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Collections;

[TestFixture]
public sealed class BoundedLruCacheTests
{
    [Test]
    public void Set_ThenTryGet_ReturnsValue()
    {
        var cache = new BoundedLruCache<string, int>(4);
        cache.Set("a", 1);

        cache.TryGet("a", out var value).Should().BeTrue();
        value.Should().Be(1);
    }

    [Test]
    public void TryGet_MissingKey_ReturnsFalse()
    {
        var cache = new BoundedLruCache<string, int>(4);

        cache.TryGet("absent", out _).Should().BeFalse();
    }

    [Test]
    public void Set_BeyondCapacity_EvictsLeastRecentlyUsed()
    {
        var cache = new BoundedLruCache<int, int>(2);
        cache.Set(1, 10);
        cache.Set(2, 20);
        cache.Set(3, 30); // evicts key 1

        cache.TryGet(1, out _).Should().BeFalse();
        cache.TryGet(2, out _).Should().BeTrue();
        cache.TryGet(3, out _).Should().BeTrue();
        cache.Count.Should().Be(2);
    }

    [Test]
    public void TryGet_PromotesToMostRecentlyUsed()
    {
        var cache = new BoundedLruCache<int, int>(2);
        cache.Set(1, 10);
        cache.Set(2, 20);

        cache.TryGet(1, out _).Should().BeTrue(); // promote key 1 — key 2 is now LRU
        cache.Set(3, 30);                          // evicts key 2, not key 1

        cache.TryGet(1, out _).Should().BeTrue();
        cache.TryGet(2, out _).Should().BeFalse();
    }

    [Test]
    public void Set_ExistingKey_RefreshesWithoutEviction()
    {
        var cache = new BoundedLruCache<int, int>(2);
        cache.Set(1, 10);
        cache.Set(2, 20);
        cache.Set(1, 11); // refresh key 1 — also promotes it
        cache.Set(3, 30); // evicts key 2

        cache.TryGet(1, out var v).Should().BeTrue();
        v.Should().Be(11);
        cache.TryGet(2, out _).Should().BeFalse();
        cache.Count.Should().Be(2);
    }

    [Test]
    public void Remove_ExistingKey_DropsEntry()
    {
        var cache = new BoundedLruCache<int, int>(2);
        cache.Set(1, 10);

        cache.Remove(1).Should().BeTrue();
        cache.TryGet(1, out _).Should().BeFalse();
        cache.Count.Should().Be(0);
    }

    [Test]
    public void Remove_MissingKey_ReturnsFalse()
    {
        new BoundedLruCache<int, int>(2).Remove(1).Should().BeFalse();
    }

    [Test]
    public void Clear_DropsAllEntries()
    {
        var cache = new BoundedLruCache<int, int>(4);
        cache.Set(1, 10);
        cache.Set(2, 20);

        cache.Clear();

        cache.Count.Should().Be(0);
        cache.TryGet(1, out _).Should().BeFalse();
    }

    [Test]
    public void ConcurrentAccess_KeepsCapacityAndConsistency()
    {
        var cache = new BoundedLruCache<int, byte[]>(16);

        Parallel.For(0, 8, worker =>
        {
            for (var i = 0; i < 200; i++)
            {
                var key = (worker * 97 + i) % 64;
                cache.Set(key, new byte[] { (byte)key });
                cache.TryGet(key, out _);
                if (i % 7 == 0)
                {
                    cache.Remove((key + 1) % 64);
                }
            }
        });

        cache.Count.Should().BeLessThanOrEqualTo(16);
        // Every retrievable entry is self-consistent (key == stored byte) — no torn writes.
        for (var key = 0; key < 64; key++)
        {
            if (cache.TryGet(key, out var bytes))
            {
                bytes.Should().ContainSingle().Which.Should().Be((byte)key);
            }
        }
    }

    [Test]
    public void Constructor_ZeroOrNegativeCapacity_Throws()
    {
        var act = () => new BoundedLruCache<int, int>(0);
        act.Should().Throw<System.ArgumentOutOfRangeException>();
    }
}
