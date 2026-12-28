namespace Percolator.Infrastructure.Postgres.Tests.Contracts;

using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Tier-2 contract parity for the group-ledger head + member sets — rehydrate
/// invariants (≥1 active admin), epoch advance, member transitions.
/// </summary>
public abstract class RelayLedgerRepositoryContractTests
{
    protected abstract Task<IRelayLedgerRepository> CreateRepositoryAsync();
    protected abstract Task ResetAsync();

    [SetUp]
    public Task SetUp() => ResetAsync();

    protected static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    protected static RelayGroupLedger NewLedger(
        ChannelId? channelId = null,
        PublicIdentityId? relayIdentityId = null,
        uint epoch = 1,
        byte[]? adminCiphertext = null)
    {
        var admin = adminCiphertext ?? RandomBytes(65);
        var members = new[]
        {
            new RelayMemberEntry(
                UuidCiphertextBytes.FromSpan(admin),
                ChannelRole.Admin,
                new EpochNumber(1u),
                DateTimeOffset.UtcNow,
                null),
        };

        return RelayGroupLedger.Rehydrate(
            channelId ?? ChannelId.New(),
            relayIdentityId ?? PublicIdentityId.New(),
            new EpochNumber(epoch),
            EncryptedFieldBytes.FromSpan(RandomBytes(48)),
            EncryptedFieldBytes.FromSpan(RandomBytes(16)),
            ZkGroupPublicParams.FromSpan(RandomBytes(10)),
            members,
            Array.Empty<RelayPendingMemberEntry>(),
            DateTimeOffset.UtcNow);
    }

    [Test]
    public async Task Save_ThenGet_RoundTripsLedger()
    {
        var repo = await CreateRepositoryAsync();
        var channelId = ChannelId.New();
        var ledger = NewLedger(channelId, epoch: 3);

        await repo.SaveAsync(ledger);

        var loaded = await repo.GetByChannelIdAsync(channelId);
        loaded.Should().NotBeNull();
        loaded!.CurrentEpoch.Value.Should().Be(3u);
        loaded.ActiveMembers.Should().HaveCount(1);
    }

    [Test]
    public async Task Get_UnknownChannel_ReturnsNull()
    {
        var repo = await CreateRepositoryAsync();
        (await repo.GetByChannelIdAsync(ChannelId.New())).Should().BeNull();
    }

    [Test]
    public async Task Save_SecondCommit_AdvancesEpochAndMembers()
    {
        var repo = await CreateRepositoryAsync();
        var channelId = ChannelId.New();
        var relayId = PublicIdentityId.New();
        var adminCipher = RandomBytes(65);

        await repo.SaveAsync(NewLedger(channelId, relayId, epoch: 1, adminCiphertext: adminCipher));

        var memberCipher = RandomBytes(65);
        var advanced = RelayGroupLedger.Rehydrate(
            channelId,
            relayId,
            new EpochNumber(2u),
            EncryptedFieldBytes.FromSpan(RandomBytes(48)),
            EncryptedFieldBytes.FromSpan(RandomBytes(16)),
            ZkGroupPublicParams.FromSpan(RandomBytes(10)),
            new[]
            {
                new RelayMemberEntry(UuidCiphertextBytes.FromSpan(adminCipher), ChannelRole.Admin,
                    new EpochNumber(1u), DateTimeOffset.UtcNow, null),
                new RelayMemberEntry(UuidCiphertextBytes.FromSpan(memberCipher), ChannelRole.Member,
                    new EpochNumber(2u), DateTimeOffset.UtcNow, null),
            },
            Array.Empty<RelayPendingMemberEntry>(),
            DateTimeOffset.UtcNow);

        await repo.SaveAsync(advanced);

        var loaded = await repo.GetByChannelIdAsync(channelId);
        loaded!.CurrentEpoch.Value.Should().Be(2u);
        loaded.ActiveMembers.Should().HaveCount(2);
    }

    [Test]
    public async Task Save_StaleObservedEpoch_ConflictsOnDomainResult()
    {
        var repo = await CreateRepositoryAsync();
        var channelId = ChannelId.New();
        var relayId = PublicIdentityId.New();
        var adminCipher = RandomBytes(65);

        await repo.SaveAsync(NewLedger(channelId, relayId, epoch: 1, adminCiphertext: adminCipher));
        await repo.SaveAsync(NewLedger(channelId, relayId, epoch: 2, adminCiphertext: adminCipher));

        // A writer holding a stale head (epoch observed at 1) commits epoch 2 while
        // the store is already at 2 — the CAS must reject, not lost-update.
        var stale = NewLedger(channelId, relayId, epoch: 2, adminCiphertext: adminCipher);
        var conflict = await repo.SaveAsync(stale);

        conflict.IsFailure.Should().BeTrue();
        conflict.Error!.Code.Should().Be(Percolator.Domain.Common.DomainErrorCodes.EpochConflict);

        var head = await repo.GetByChannelIdAsync(channelId);
        head!.CurrentEpoch.Value.Should().Be(2u);
    }

    [Test]
    public async Task GetAllForRelay_ReturnsOnlyOwnChannels()
    {
        var repo = await CreateRepositoryAsync();
        var relayA = PublicIdentityId.New();
        var channelA = ChannelId.New();

        await repo.SaveAsync(NewLedger(channelA, relayA));
        await repo.SaveAsync(NewLedger(ChannelId.New(), PublicIdentityId.New()));

        var mine = await repo.GetAllForRelayAsync(relayA);
        mine.Should().HaveCount(1);
        mine[0].ChannelId.Should().Be(channelA);
    }
}

[TestFixture]
public sealed class SqliteRelayLedgerRepositoryContractTests : RelayLedgerRepositoryContractTests
{
    private SqliteRelayTestDbFactory _factory = null!;

    [TearDown]
    public void FixtureTearDown()
    {
        _factory?.Dispose();
        _factory = null!;
    }

    protected override Task<IRelayLedgerRepository> CreateRepositoryAsync() =>
        Task.FromResult<IRelayLedgerRepository>(
            new Percolator.Infrastructure.Persistence.Repositories.SqliteRelayLedgerRepository(_factory));

    protected override Task ResetAsync()
    {
        _factory?.Dispose();
        _factory = new SqliteRelayTestDbFactory();
        return Task.CompletedTask;
    }
}

[TestFixture]
public sealed class PostgresRelayLedgerRepositoryContractTests : RelayLedgerRepositoryContractTests
{
    protected override Task<IRelayLedgerRepository> CreateRepositoryAsync() =>
        Task.FromResult<IRelayLedgerRepository>(
            new Infrastructure.Postgres.Persistence.Repositories.PostgresRelayLedgerRepository(PostgresFixture.ContextFactory));

    protected override Task ResetAsync() => PostgresFixture.ResetAsync();
}
