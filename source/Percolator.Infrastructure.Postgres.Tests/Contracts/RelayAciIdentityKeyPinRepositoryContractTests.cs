namespace Percolator.Infrastructure.Postgres.Tests.Contracts;

using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Tier-2 contract parity for the TOFU ACI→identity-key pin store: insert-if-absent
/// single-winner semantics and blind reads (§3.3 — the pin must not join to mailboxes).
/// </summary>
public abstract class RelayAciIdentityKeyPinRepositoryContractTests
{
    protected abstract Task<IRelayAciIdentityKeyPinRepository> CreateRepositoryAsync();
    protected abstract Task ResetAsync();

    [SetUp]
    public Task SetUp() => ResetAsync();

    private static IdentityKey RandomKey() =>
        IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));

    [Test]
    public async Task GetPinnedKey_UnknownAci_ReturnsNull()
    {
        var repo = await CreateRepositoryAsync();
        (await repo.GetPinnedKeyAsync(PublicIdentityId.New())).Should().BeNull();
    }

    [Test]
    public async Task TryPin_FirstSight_Wins_AndSecondLoses()
    {
        var repo = await CreateRepositoryAsync();
        var aci = PublicIdentityId.New();
        var winner = RandomKey();
        var loser = RandomKey();

        (await repo.TryPinAsync(aci, winner, DateTimeOffset.UtcNow)).Should().BeTrue();
        (await repo.TryPinAsync(aci, loser, DateTimeOffset.UtcNow)).Should().BeFalse();

        var pinned = await repo.GetPinnedKeyAsync(aci);
        pinned.Should().NotBeNull();
        pinned!.Span.ToArray().Should().Equal(winner.Span.ToArray());
    }

    [Test]
    public async Task TryPin_DifferentAcis_AreIndependent()
    {
        var repo = await CreateRepositoryAsync();
        (await repo.TryPinAsync(PublicIdentityId.New(), RandomKey(), DateTimeOffset.UtcNow)).Should().BeTrue();
        (await repo.TryPinAsync(PublicIdentityId.New(), RandomKey(), DateTimeOffset.UtcNow)).Should().BeTrue();
    }
}

[TestFixture]
public sealed class SqliteRelayAciIdentityKeyPinRepositoryContractTests : RelayAciIdentityKeyPinRepositoryContractTests
{
    private SqliteRelayTestDbFactory _factory = null!;

    [TearDown]
    public void FixtureTearDown()
    {
        _factory?.Dispose();
        _factory = null!;
    }

    protected override Task<IRelayAciIdentityKeyPinRepository> CreateRepositoryAsync() =>
        Task.FromResult<IRelayAciIdentityKeyPinRepository>(
            new Percolator.Infrastructure.Persistence.Repositories.SqliteRelayAciIdentityKeyPinRepository(_factory));

    protected override Task ResetAsync()
    {
        _factory?.Dispose();
        _factory = new SqliteRelayTestDbFactory();
        return Task.CompletedTask;
    }
}

[TestFixture]
public sealed class PostgresRelayAciIdentityKeyPinRepositoryContractTests : RelayAciIdentityKeyPinRepositoryContractTests
{
    protected override Task<IRelayAciIdentityKeyPinRepository> CreateRepositoryAsync() =>
        Task.FromResult<IRelayAciIdentityKeyPinRepository>(
            new Infrastructure.Postgres.Persistence.Repositories.PostgresRelayAciIdentityKeyPinRepository(PostgresFixture.ContextFactory));

    protected override Task ResetAsync() => PostgresFixture.ResetAsync();
}
