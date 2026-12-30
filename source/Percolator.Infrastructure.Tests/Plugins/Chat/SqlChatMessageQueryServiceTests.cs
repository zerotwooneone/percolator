namespace Percolator.Infrastructure.Tests.Plugins.Chat;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public sealed class SqlChatMessageQueryServiceTests
{
    [Test]
    public async Task PagedTimeline_ClampsToLimitAndOffset()
    {
        using var testDb = new SqliteTestDb();
        var repo = new SqlChatMessageRepository(testDb.ContextFactory);
        var queryService = new SqlChatMessageQueryService(testDb.ContextFactory);

        var channelId = ChannelId.New();
        var authorId = Domain.Identities.PublicIdentityId.New();

        // Seed 10 messages with timestamps 1000 to 1009
        for (ulong i = 0; i < 10; i++)
        {
            var msg = new ChatMessage(
                PayloadId.New(),
                channelId,
                authorId,
                1000UL + i,
                $"Message {i}");

            await repo.AddAsync(msg);
        }

        // Add 1 expired message
        var expiredMsg = new ChatMessage(
            PayloadId.New(),
            channelId,
            authorId,
            1010UL,
            "Expired Message",
            expiresAtUnixMs: 1020UL);
        await repo.AddAsync(expiredMsg);

        ulong currentTimestampMs = 2000UL; // after expiration

        // 1. Query latest 5 messages
        var page1 = await queryService.GetMessagesAsync(
            channelId,
            before: null,
            limit: 5,
            currentTimestampMs: currentTimestampMs);

        page1.Count.Should().Be(5);
        // Ordered chronologically: timestamps 1005, 1006, 1007, 1008, 1009
        page1[0].TimestampUnixMs.Should().Be(1005UL);
        page1[4].TimestampUnixMs.Should().Be(1009UL);

        // 2. Query next page using beforeTimestampMs = 1005
        var page2 = await queryService.GetMessagesAsync(
            channelId,
            before: MessagePageCursor.FromTimestampMs(1005UL),
            limit: 5,
            currentTimestampMs: currentTimestampMs);

        page2.Count.Should().Be(5);
        // Ordered chronologically: timestamps 1000, 1001, 1002, 1003, 1004
        page2[0].TimestampUnixMs.Should().Be(1000UL);
        page2[4].TimestampUnixMs.Should().Be(1004UL);

        // 3. Clamping limit
        var smallPage = await queryService.GetMessagesAsync(
            channelId,
            before: null,
            limit: 2,
            currentTimestampMs: currentTimestampMs);

        smallPage.Count.Should().Be(2);
        smallPage[0].TimestampUnixMs.Should().Be(1008UL);
        smallPage[1].TimestampUnixMs.Should().Be(1009UL);
    }

    [Test]
    public async Task Timeline_OrdersByEffectiveOrderingKey_NotSenderTimestamp()
    {
        using var testDb = new SqliteTestDb();
        var repo = new SqlChatMessageRepository(testDb.ContextFactory);
        var queryService = new SqlChatMessageQueryService(testDb.ContextFactory);

        var channelId = ChannelId.New();
        var authorId = Domain.Identities.PublicIdentityId.New();

        // Peer clock skew: sender timestamps disagree with relay receive order.
        // Effective ordering key is COALESCE(ReceivedAtUnixMs, TimestampUnixMs).
        var early = new ChatMessage(PayloadId.New(), channelId, authorId, 3000UL, "claimed newest, received first",
            receivedAtUnixMs: 1000UL);
        var middle = new ChatMessage(PayloadId.New(), channelId, authorId, 2000UL, "received second",
            receivedAtUnixMs: 2000UL);
        var late = new ChatMessage(PayloadId.New(), channelId, authorId, 1000UL, "claimed oldest, received last",
            receivedAtUnixMs: 3000UL);

        await repo.AddAsync(early);
        await repo.AddAsync(middle);
        await repo.AddAsync(late);

        var page = await queryService.GetMessagesAsync(
            channelId, before: null, limit: 10, currentTimestampMs: 4000UL);

        page.Select(m => m.Id).Should().Equal(new[] { early.Id, middle.Id, late.Id },
            "receive-time ordering is authoritative over the sender-claimed timestamp");
        page.Select(m => m.ReceivedAtUnixMs).Should().Equal(1000UL, 2000UL, 3000UL);
    }

    [Test]
    public async Task Timeline_FallsBackToSenderTimestamp_WhenReceiveTimeMissing()
    {
        using var testDb = new SqliteTestDb();
        var repo = new SqlChatMessageRepository(testDb.ContextFactory);
        var queryService = new SqlChatMessageQueryService(testDb.ContextFactory);

        var channelId = ChannelId.New();
        var authorId = Domain.Identities.PublicIdentityId.New();

        // Legacy row without ReceivedAtUnixMs sorts on its sender timestamp.
        var legacy = new ChatMessage(PayloadId.New(), channelId, authorId, 1500UL, "legacy");
        var stamped = new ChatMessage(PayloadId.New(), channelId, authorId, 1000UL, "stamped",
            receivedAtUnixMs: 2000UL);

        await repo.AddAsync(legacy);
        await repo.AddAsync(stamped);

        var page = await queryService.GetMessagesAsync(
            channelId, before: null, limit: 10, currentTimestampMs: 4000UL);

        page.Select(m => m.Id).Should().Equal(legacy.Id, stamped.Id);
    }

    [Test]
    public async Task SameMillisecondBurst_PagesDeterministicallyWithoutDupesOrSkips()
    {
        using var testDb = new SqliteTestDb();
        var repo = new SqlChatMessageRepository(testDb.ContextFactory);
        var queryService = new SqlChatMessageQueryService(testDb.ContextFactory);

        var channelId = ChannelId.New();
        var authorId = Domain.Identities.PublicIdentityId.New();

        // Six messages sharing one ordering millisecond plus older/newer neighbours.
        const ulong burstMs = 5000UL;
        var seeded = new List<ChatMessage>
        {
            new(PayloadId.New(), channelId, authorId, 4999UL, "before burst", receivedAtUnixMs: 4999UL),
            new(PayloadId.New(), channelId, authorId, 5001UL, "after burst", receivedAtUnixMs: 5001UL)
        };
        for (int i = 0; i < 6; i++)
        {
            seeded.Add(new ChatMessage(
                PayloadId.New(), channelId, authorId, burstMs, $"burst {i}", receivedAtUnixMs: burstMs));
        }

        foreach (var m in seeded)
        {
            await repo.AddAsync(m);
        }

        // Backward pagination: each page returns the newest `limit` messages older than
        // the cursor, in chronological order — so the next cursor is the page's OLDEST
        // row (page[0]). The walk proceeds newest→oldest in (sortKey, id) DESC order.
        var expectedDesc = seeded
            .OrderByDescending(m => m.ReceivedAtUnixMs ?? m.TimestampUnixMs)
            .ThenByDescending(m => m.Id.Value.ToString(), StringComparer.Ordinal)
            .ToList();

        var collected = new List<ChatMessageReadModel>();
        MessagePageCursor? cursor = null;
        const int pageSize = 3;
        while (true)
        {
            var page = await queryService.GetMessagesAsync(
                channelId, before: cursor, limit: pageSize, currentTimestampMs: 10_000UL);
            if (page.Count == 0)
            {
                break;
            }

            collected.AddRange(page);
            var oldest = page[0];
            cursor = MessagePageCursor.Create(oldest.ReceivedAtUnixMs ?? oldest.TimestampUnixMs, oldest.Id);

            if (collected.Count > seeded.Count + pageSize)
            {
                Assert.Fail("Paging did not terminate — cursor is not advancing.");
            }
        }

        collected.Should().HaveCount(seeded.Count);
        collected.Select(m => m.Id).Should().OnlyHaveUniqueItems("no page may repeat a message");

        // Each page is internally chronological; pages arrive newest→oldest.
        var expected = expectedDesc
            .Select((m, i) => (m, i))
            .GroupBy(x => x.i / pageSize)
            .SelectMany(g => g.Reverse().Select(x => x.m))
            .ToList();
        collected.Select(m => m.Id).Should().Equal(expected.Select(m => m.Id),
            "same-millisecond bursts must paginate in a single deterministic order");

        // Re-paging must be repeatable — the cursor is deterministic.
        var firstPage = await queryService.GetMessagesAsync(
            channelId, before: null, limit: pageSize, currentTimestampMs: 10_000UL);
        firstPage.Select(m => m.Id).Should().Equal(collected.Take(pageSize).Select(m => m.Id));
    }
}
