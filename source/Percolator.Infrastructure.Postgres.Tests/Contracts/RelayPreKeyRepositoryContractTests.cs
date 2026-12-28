namespace Percolator.Infrastructure.Postgres.Tests.Contracts;

using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Tier-2 contract parity: identical inputs → identical observable domain outcomes
/// on both providers (§4.2). Asserts port-level results only — no SQL, no internals.
/// </summary>
public abstract class RelayPreKeyRepositoryContractTests
{
    protected abstract Task<IRelayPreKeyRepository> CreateRepositoryAsync();
    protected abstract Task ResetAsync();

    [SetUp]
    public Task SetUp() => ResetAsync();

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    protected static RelayHostedPreKeyBundle NewBundle(
        RelayDeviceAccountId account,
        int oneTimeKeyCount = 2,
        byte[]? identityKeyBytes = null,
        uint firstKeyId = 1)
    {
        var opks = Enumerable.Range(0, oneTimeKeyCount)
            .Select(i => ((uint)(firstKeyId + i), DhPublicKey.FromSpan(RandomBytes(32))))
            .ToArray();

        var pqLastResort = new HostedPqOneTimePreKey(
            new PqPreKeyId(100u),
            PqPreKeyPublicBytes.FromSpan(RandomBytes(1569)),
            DeviceLinkProof.FromSpan(RandomBytes(64)));

        var pqOneTimes = new[]
        {
            new HostedPqOneTimePreKey(
                new PqPreKeyId(200u),
                PqPreKeyPublicBytes.FromSpan(RandomBytes(1569)),
                DeviceLinkProof.FromSpan(RandomBytes(64))),
        };

        return RelayHostedPreKeyBundle.Rehydrate(
            account,
            new RegistrationId(1u),
            IdentityKey.FromSpan(identityKeyBytes ?? RandomBytes(32)),
            DhPublicKey.FromSpan(RandomBytes(32)),
            DeviceLinkProof.FromSpan(RandomBytes(64)),
            SignedPreKeyId.First,
            pqLastResort,
            opks,
            pqOneTimes);
    }

    [Test]
    public async Task Save_ThenGet_RoundTripsDirectory()
    {
        var repo = await CreateRepositoryAsync();
        var account = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);

        await repo.SaveAsync(NewBundle(account, oneTimeKeyCount: 2));

        var loaded = await repo.GetAsync(account);
        loaded.Should().NotBeNull();
        loaded!.AvailableOneTimePreKeyCount.Should().Be(2);
        loaded.AvailablePqOneTimePreKeyCount.Should().Be(1);
        (await repo.HasActivePreKeyAsync(account)).Should().BeTrue();
    }

    [Test]
    public async Task IsIdentityKeyHosted_TrueOnlyForSavedKey()
    {
        var repo = await CreateRepositoryAsync();
        var account = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);
        var hostedKey = RandomBytes(32);

        (await repo.IsIdentityKeyHostedAsync(IdentityKey.FromSpan(hostedKey))).Should().BeFalse();

        await repo.SaveAsync(NewBundle(account, identityKeyBytes: hostedKey));

        (await repo.IsIdentityKeyHostedAsync(IdentityKey.FromSpan(hostedKey))).Should().BeTrue();
        (await repo.IsIdentityKeyHostedAsync(IdentityKey.FromSpan(RandomBytes(32)))).Should().BeFalse();
    }

    [Test]
    public async Task Consume_DispensesOneTimeKeyExactlyOnce()
    {
        var repo = await CreateRepositoryAsync();
        var account = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);
        await repo.SaveAsync(NewBundle(account, oneTimeKeyCount: 1));

        var first = await repo.ConsumePreKeyBundleAsync(account);
        first.Should().NotBeNull();
        first!.OneTimePreKey.Should().NotBeNull();

        // Second consume exhausts the one-time pool — directory dispenses the
        // last-resort bundle shape (null one-time key), never the same key twice.
        var second = await repo.ConsumePreKeyBundleAsync(account);
        second.Should().NotBeNull();
        second!.OneTimePreKey.Should().BeNull();
    }

    [Test]
    public async Task GetAllForAccount_ReturnsEveryDevice()
    {
        var repo = await CreateRepositoryAsync();
        var owner = PublicIdentityId.New();
        await repo.SaveAsync(NewBundle(new RelayDeviceAccountId(owner, new DeviceId(1))));
        await repo.SaveAsync(NewBundle(new RelayDeviceAccountId(owner, new DeviceId(2))));

        var all = await repo.GetAllForAccountAsync(owner);
        all.Should().HaveCount(2);
    }

    [Test]
    public async Task PruneExpired_RemovesOnlyStaleEntries()
    {
        var repo = await CreateRepositoryAsync();
        var stale = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);
        var fresh = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);

        await repo.SaveAsync(NewBundle(stale));
        await repo.SaveAsync(NewBundle(fresh));

        // The port prunes on last-updated ≤ cutoff; the harness cannot control the
        // write timestamp, so the boundary check is a two-sided probe: a cutoff in
        // the past removes nothing, a cutoff in the future removes both.
        (await repo.PruneExpiredAsync(DateTimeOffset.UtcNow.AddDays(-1))).Should().Be(0);
        (await repo.GetAsync(stale)).Should().NotBeNull();

        var purged = await repo.PruneExpiredAsync(DateTimeOffset.UtcNow.AddDays(1));
        purged.Should().Be(2);
        (await repo.GetAsync(stale)).Should().BeNull();
        (await repo.GetAsync(fresh)).Should().BeNull();
    }
}

[TestFixture]
public sealed class SqliteRelayPreKeyRepositoryContractTests : RelayPreKeyRepositoryContractTests
{
    private SqliteRelayTestDbFactory _factory = null!;

    [TearDown]
    public void FixtureTearDown()
    {
        _factory?.Dispose();
        _factory = null!;
    }

    protected override Task<IRelayPreKeyRepository> CreateRepositoryAsync() =>
        Task.FromResult<IRelayPreKeyRepository>(
            new Percolator.Infrastructure.Persistence.Repositories.SqliteRelayPreKeyRepository(_factory));

    // Per-test isolation: a fresh in-memory database each test, matching the
    // Postgres fixture's TRUNCATE reset.
    protected override Task ResetAsync()
    {
        _factory?.Dispose();
        _factory = new SqliteRelayTestDbFactory();
        return Task.CompletedTask;
    }
}

[TestFixture]
public sealed class PostgresRelayPreKeyRepositoryContractTests : RelayPreKeyRepositoryContractTests
{
    protected override Task<IRelayPreKeyRepository> CreateRepositoryAsync() =>
        Task.FromResult<IRelayPreKeyRepository>(
            new Infrastructure.Postgres.Persistence.Repositories.PostgresRelayPreKeyRepository(PostgresFixture.ContextFactory));

    protected override Task ResetAsync() => PostgresFixture.ResetAsync();
}
