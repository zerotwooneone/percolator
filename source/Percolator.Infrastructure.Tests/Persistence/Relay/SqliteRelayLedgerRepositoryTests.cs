namespace Percolator.Infrastructure.Tests.Persistence.Relay;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public class SqliteRelayLedgerRepositoryTests
{
    private SqliteTestDb _testDb = null!;
    private SqliteRelayLedgerRepository _repository = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repository = new SqliteRelayLedgerRepository(_testDb.DbContext);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    [Test]
    public async Task SaveAndLoadLedger_PreservesEpochRosterAndPublicParams()
    {
        // Arrange — the blind relay persists zero routing tokens; only the opaque
        // roster blob, epoch, and public params round-trip (session-flow §8.3).
        var channelId = ChannelId.New();
        var relayId = Domain.Identities.PublicIdentityId.New();
        var epoch = new EpochNumber(1);
        var rosterBytes = new byte[64];
        rosterBytes[0] = 0x42;
        var rosterBlob = EncryptedEntriesBlob.FromSpan(rosterBytes);
        var paramBytes = new byte[32];
        paramBytes[0] = 0x07;
        var publicParams = ZkGroupPublicParams.FromSpan(paramBytes);
        var roleSets = new HashSet<UuidCiphertextBytes>
        {
            UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x42, 65).ToArray())
        };

        var ledger = RelayGroupLedger.Rehydrate(
            channelId,
            relayId,
            epoch,
            rosterBlob,
            publicParams,
            new HashSet<UuidCiphertextBytes>(roleSets),
            new HashSet<UuidCiphertextBytes>(roleSets),
            new HashSet<UuidCiphertextBytes>(),
            DateTimeOffset.UtcNow);

        // Act - Save genesis ledger
        await _repository.SaveAsync(ledger);

        // Assert - Reload in fresh context
        using var newContext = _testDb.CreateNewContext();
        var newRepo = new SqliteRelayLedgerRepository(newContext);
        var loaded = await newRepo.GetByChannelIdAsync(channelId);

        loaded.Should().NotBeNull();
        loaded!.ChannelId.Should().Be(channelId);
        loaded.RelayIdentityId.Should().Be(relayId);
        loaded.CurrentEpoch.Value.Should().Be(1);
        loaded.EncryptedRosterBlob.Span.ToArray().Should().Equal(rosterBytes);
        loaded.PublicParams.Span.ToArray().Should().Equal(paramBytes);

        // Act - Mutate epoch and roster, re-save
        var newRosterBytes = new byte[80];
        newRosterBytes[0] = 0x99;
        var updatedLedger = RelayGroupLedger.Rehydrate(
            channelId,
            relayId,
            new EpochNumber(2),
            EncryptedEntriesBlob.FromSpan(newRosterBytes),
            publicParams,
            new HashSet<UuidCiphertextBytes>(roleSets),
            new HashSet<UuidCiphertextBytes>(roleSets),
            new HashSet<UuidCiphertextBytes>(),
            DateTimeOffset.UtcNow);

        await newRepo.SaveAsync(updatedLedger);

        // Assert - Reload and verify the update round-trips
        using var thirdContext = _testDb.CreateNewContext();
        var thirdRepo = new SqliteRelayLedgerRepository(thirdContext);
        var reloaded = await thirdRepo.GetByChannelIdAsync(channelId);

        reloaded.Should().NotBeNull();
        reloaded!.CurrentEpoch.Value.Should().Be(2);
        reloaded.EncryptedRosterBlob.Span.ToArray().Should().Equal(newRosterBytes);
        reloaded.AdminUuidCiphertexts.Should().Equal(roleSets);
        reloaded.ActiveUuidCiphertexts.Should().Equal(roleSets);
        reloaded.PendingUuidCiphertexts.Should().BeEmpty();
    }
}
