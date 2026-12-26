namespace Percolator.Simulator.Tests.Nodes;

using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Identities;
using Percolator.Simulator.Features.Nodes;

[TestFixture]
public sealed class PersonaAvatarPngCacheTests
{
    [Test]
    public void TryGet_AfterSet_ReturnsCachedBytes()
    {
        var cache = new PersonaAvatarPngCache();
        var peerId = PublicIdentityId.New();
        var png = new byte[] { 1, 2, 3 };

        cache.Set(peerId, 1, png);

        cache.TryGet(peerId, 1, out var cached).Should().BeTrue();
        cached.Should().BeSameAs(png);
    }

    [Test]
    public void TryGet_DifferentRevision_Misses()
    {
        var cache = new PersonaAvatarPngCache();
        var peerId = PublicIdentityId.New();

        cache.Set(peerId, 1, new byte[] { 1 });

        cache.TryGet(peerId, 2, out var cached).Should().BeFalse();
        cached.Should().BeNull();
    }

    [Test]
    public void Set_NullPng_StillCachesAsHit()
    {
        var cache = new PersonaAvatarPngCache();
        var peerId = PublicIdentityId.New();

        cache.Set(peerId, 1, null);

        cache.TryGet(peerId, 1, out var cached).Should().BeTrue();
        cached.Should().BeNull();
    }

    [Test]
    public void Set_BeyondCapacity_EvictsLeastRecentlyUsed()
    {
        var cache = new PersonaAvatarPngCache();
        var peers = Enumerable.Range(0, 65).Select(_ => PublicIdentityId.New()).ToArray();

        foreach (var peer in peers)
        {
            cache.Set(peer, 1, new byte[] { 1 });
        }

        cache.TryGet(peers[0], 1, out _).Should().BeFalse("the oldest entry is evicted first");
        cache.TryGet(peers[1], 1, out _).Should().BeTrue("only the single least-recently-used entry is evicted");
        cache.TryGet(peers[64], 1, out _).Should().BeTrue("the most recently set entry survives");
    }

    [Test]
    public void TryGet_Hit_PromotesEntryToMostRecentlyUsed()
    {
        var cache = new PersonaAvatarPngCache();
        var peers = Enumerable.Range(0, 64).Select(_ => PublicIdentityId.New()).ToArray();

        foreach (var peer in peers)
        {
            cache.Set(peer, 1, new byte[] { 1 });
        }

        // Touch the oldest entry so it is no longer the LRU candidate.
        cache.TryGet(peers[0], 1, out _).Should().BeTrue();

        cache.Set(PublicIdentityId.New(), 1, new byte[] { 1 });

        cache.TryGet(peers[0], 1, out _).Should().BeTrue("it was promoted by the hit");
        cache.TryGet(peers[1], 1, out _).Should().BeFalse("the untouched oldest entry was evicted instead");
    }
}
