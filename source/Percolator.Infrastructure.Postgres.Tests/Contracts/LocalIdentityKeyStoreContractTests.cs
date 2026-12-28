namespace Percolator.Infrastructure.Postgres.Tests.Contracts;

using System.Security.Cryptography;
using System.Threading.Tasks;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Tier-2 contract parity for the vault identity-key store — the relay's root
/// signing material (§3.2: the table carries secrets at rest).
/// </summary>
public abstract class LocalIdentityKeyStoreContractTests
{
    protected abstract Task<ILocalIdentityKeyStore> CreateStoreAsync();
    protected abstract Task ResetAsync();

    [SetUp]
    public Task SetUp() => ResetAsync();

    [Test]
    public async Task Get_UnknownIdentity_ReturnsNulls()
    {
        var store = await CreateStoreAsync();
        var unknown = PublicIdentityId.New();

        (await store.GetIdentityPrivateKeyAsync(unknown)).Should().BeNull();
        (await store.GetIdentityPublicKeyAsync(unknown)).Should().BeNull();
        (await store.GetProfileKeyAsync(unknown)).Should().BeNull();
    }

    [Test]
    public async Task Save_ThenGet_RoundTripsKeys()
    {
        var store = await CreateStoreAsync();
        var identityId = PublicIdentityId.New();
        using var privKey = EphemeralPrivateKey.FromSpan(RandomNumberGenerator.GetBytes(32));
        var pubKey = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));
        using var profileKey = ProfileKey.Generate();

        await store.SaveIdentityKeysAsync(identityId, privKey, pubKey, profileKey);

        using var loadedPriv = await store.GetIdentityPrivateKeyAsync(identityId);
        loadedPriv.Should().NotBeNull();
        loadedPriv!.Span.ToArray().Should().Equal(privKey.Span.ToArray());

        var loadedPub = await store.GetIdentityPublicKeyAsync(identityId);
        loadedPub!.Span.ToArray().Should().Equal(pubKey.Span.ToArray());
    }

    [Test]
    public async Task RotateProfileKey_ProducesDifferentKey()
    {
        var store = await CreateStoreAsync();
        var identityId = PublicIdentityId.New();
        using var privKey = EphemeralPrivateKey.FromSpan(new byte[32]);
        var pubKey = IdentityKey.FromSpan(new byte[32]);
        using var profileKey = ProfileKey.Generate();
        await store.SaveIdentityKeysAsync(identityId, privKey, pubKey, profileKey);

        using var rotated = await store.RotateProfileKeyAsync(identityId);

        rotated.Span.ToArray().Should().NotEqual(profileKey.Span.ToArray());
        using var loaded = await store.GetProfileKeyAsync(identityId);
        loaded!.Span.ToArray().Should().Equal(rotated.Span.ToArray());
    }

    [Test]
    public async Task Delete_RemovesAllKeyMaterial()
    {
        var store = await CreateStoreAsync();
        var identityId = PublicIdentityId.New();
        using var privKey = EphemeralPrivateKey.FromSpan(new byte[32]);
        await store.SaveIdentityKeysAsync(identityId, privKey,
            IdentityKey.FromSpan(new byte[32]), ProfileKey.Generate());

        await store.DeleteIdentityKeysAsync(identityId);

        (await store.GetIdentityPublicKeyAsync(identityId)).Should().BeNull();
        (await store.GetProfileKeyAsync(identityId)).Should().BeNull();
    }
}

[TestFixture]
public sealed class SqliteLocalIdentityKeyStoreContractTests : LocalIdentityKeyStoreContractTests
{
    private SqliteRelayTestDbFactory _factory = null!;

    [TearDown]
    public void FixtureTearDown()
    {
        _factory?.Dispose();
        _factory = null!;
    }

    protected override Task<ILocalIdentityKeyStore> CreateStoreAsync() =>
        Task.FromResult<ILocalIdentityKeyStore>(
            new Percolator.Infrastructure.Persistence.Repositories.SqliteLocalIdentityKeyStore(_factory));

    protected override Task ResetAsync()
    {
        _factory?.Dispose();
        _factory = new SqliteRelayTestDbFactory();
        return Task.CompletedTask;
    }
}

[TestFixture]
public sealed class PostgresLocalIdentityKeyStoreContractTests : LocalIdentityKeyStoreContractTests
{
    protected override Task<ILocalIdentityKeyStore> CreateStoreAsync() =>
        Task.FromResult<ILocalIdentityKeyStore>(
            new Infrastructure.Postgres.Persistence.Repositories.PostgresLocalIdentityKeyStore(PostgresFixture.ContextFactory));

    protected override Task ResetAsync() => PostgresFixture.ResetAsync();
}
