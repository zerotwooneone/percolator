namespace Percolator.Infrastructure.Postgres.Tests.Contracts;

using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Tier-2 contract parity for the hosted-profile slot store — write-token
/// authorization, revision monotonicity, and expiry pruning.
/// </summary>
public abstract class RelayProfileRepositoryContractTests
{
    protected abstract Task<IRelayProfileRepository> CreateRepositoryAsync();
    protected abstract Task ResetAsync();

    [SetUp]
    public Task SetUp() => ResetAsync();

    private static RelayHostedProfileSlot NewSlot(
        BlindedProfileLocator locator,
        byte[] writeTokenHash,
        uint revision = 1,
        DateTimeOffset? expiresAtUtc = null) =>
        new(locator,
            writeTokenHash,
            new ProfileCiphertextPackage(new byte[12], new byte[1040]),
            revision,
            expiresAtUtc ?? DateTimeOffset.UtcNow.AddDays(7));

    [Test]
    public async Task Save_ThenGet_RoundTripsSlot()
    {
        var repo = await CreateRepositoryAsync();
        var locator = BlindedProfileLocator.FromSpan(new byte[32]);
        var tokenHash = SHA256.HashData(new byte[32]);

        (await repo.SaveSlotAsync(NewSlot(locator, tokenHash, revision: 1))).IsSuccess.Should().BeTrue();

        var retrieved = await repo.GetSlotAsync(locator);
        retrieved.Should().NotBeNull();
        retrieved!.Revision.Should().Be(1);
    }

    [Test]
    public async Task Save_WrongWriteToken_Rejected()
    {
        var repo = await CreateRepositoryAsync();
        var locator = BlindedProfileLocator.FromSpan(new byte[32]);
        var tokenHash = SHA256.HashData(new byte[32]);

        await repo.SaveSlotAsync(NewSlot(locator, tokenHash, revision: 1));

        var wrongHash = SHA256.HashData(RandomNumberGenerator.GetBytes(32));
        var bad = await repo.SaveSlotAsync(NewSlot(locator, wrongHash, revision: 2));
        bad.IsSuccess.Should().BeFalse();
        bad.Error.Code.Should().Be("UNAUTHORIZED_PROFILE_WRITE");
    }

    [Test]
    public async Task Save_StaleRevision_Rejected()
    {
        var repo = await CreateRepositoryAsync();
        var locator = BlindedProfileLocator.FromSpan(new byte[32]);
        var tokenHash = SHA256.HashData(new byte[32]);

        await repo.SaveSlotAsync(NewSlot(locator, tokenHash, revision: 2));

        var stale = await repo.SaveSlotAsync(NewSlot(locator, tokenHash, revision: 1));
        stale.IsSuccess.Should().BeFalse();
        stale.Error.Code.Should().Be("STALE_PROFILE_REVISION");
    }

    [Test]
    public async Task Save_ValidTokenHigherRevision_Advances()
    {
        var repo = await CreateRepositoryAsync();
        var locator = BlindedProfileLocator.FromSpan(new byte[32]);
        var tokenHash = SHA256.HashData(new byte[32]);

        await repo.SaveSlotAsync(NewSlot(locator, tokenHash, revision: 1));
        var updated = await repo.SaveSlotAsync(NewSlot(locator, tokenHash, revision: 2,
            expiresAtUtc: DateTimeOffset.UtcNow.AddDays(14)));

        updated.IsSuccess.Should().BeTrue();
        (await repo.GetSlotAsync(locator))!.Revision.Should().Be(2);
    }

    [Test]
    public async Task PruneExpired_RemovesOnlyExpiredSlots()
    {
        var repo = await CreateRepositoryAsync();
        var expired = BlindedProfileLocator.FromSpan(RandomNumberGenerator.GetBytes(32));
        var live = BlindedProfileLocator.FromSpan(RandomNumberGenerator.GetBytes(32));

        await repo.SaveSlotAsync(NewSlot(expired, SHA256.HashData(new byte[32]),
            expiresAtUtc: DateTimeOffset.UtcNow.AddDays(-1)));
        await repo.SaveSlotAsync(NewSlot(live, SHA256.HashData(new byte[32]),
            expiresAtUtc: DateTimeOffset.UtcNow.AddDays(7)));

        var purged = await repo.PruneExpiredAsync(DateTimeOffset.UtcNow);
        purged.Should().Be(1);
        (await repo.GetSlotAsync(expired)).Should().BeNull();
        (await repo.GetSlotAsync(live)).Should().NotBeNull();
    }
}

[TestFixture]
public sealed class SqliteRelayProfileRepositoryContractTests : RelayProfileRepositoryContractTests
{
    private SqliteRelayTestDbFactory _factory = null!;

    [TearDown]
    public void FixtureTearDown()
    {
        _factory?.Dispose();
        _factory = null!;
    }

    protected override Task<IRelayProfileRepository> CreateRepositoryAsync() =>
        Task.FromResult<IRelayProfileRepository>(
            new Percolator.Infrastructure.Persistence.Repositories.SqliteRelayProfileRepository(_factory));

    protected override Task ResetAsync()
    {
        _factory?.Dispose();
        _factory = new SqliteRelayTestDbFactory();
        return Task.CompletedTask;
    }
}

[TestFixture]
public sealed class PostgresRelayProfileRepositoryContractTests : RelayProfileRepositoryContractTests
{
    protected override Task<IRelayProfileRepository> CreateRepositoryAsync() =>
        Task.FromResult<IRelayProfileRepository>(
            new Infrastructure.Postgres.Persistence.Repositories.PostgresRelayProfileRepository(PostgresFixture.ContextFactory));

    protected override Task ResetAsync() => PostgresFixture.ResetAsync();
}
