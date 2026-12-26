namespace Percolator.Infrastructure.Tests.Persistence;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Percolator.Application.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public sealed class SqliteAuthCredentialStoreTests
{
    private SqliteTestDb _testDb = null!;
    private SqliteAuthCredentialStore _store = null!;
    private PublicIdentityId _relay;
    private PublicIdentityId _owner;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _store = new SqliteAuthCredentialStore(_testDb.ContextFactory);
        _relay = PublicIdentityId.New();
        _owner = PublicIdentityId.New();
    }

    [TearDown]
    public void TearDown() => _testDb.Dispose();

    private static CachedAuthCredential Credential(ulong redemption, byte fill = 0x11) =>
        new(
            ServerPublicParamsBytes.FromBytesOwned(new byte[] { fill, 0x22 }),
            AuthCredentialBytes.FromBytesOwned(new byte[] { fill, 0x33 }),
            redemption);

    [Test]
    public async Task SaveThenGet_RoundTripsCredential()
    {
        var credential = Credential(86_400);

        await _store.SaveAsync(_relay, _owner, credential);
        var loaded = await _store.GetAsync(_relay, _owner, 86_400);

        loaded.Should().NotBeNull();
        loaded!.Credential.Span.ToArray().Should().Equal(0x11, 0x33);
        loaded.ServerPublicParams.Span.ToArray().Should().Equal(0x11, 0x22);
        loaded.RedemptionTimeEpochSeconds.Should().Be(86_400);
    }

    [Test]
    public async Task Get_KeyedByRelayIdentityId_NotEndpoint()
    {
        // The credential is bound to the relay's cryptographic identity — a mutable
        // relay endpoint host/port edit must not orphan it. With RelayIdentityId as the
        // key there is no endpoint input to change, so lookups are stable by construction.
        await _store.SaveAsync(_relay, _owner, Credential(86_400));

        var sameRelay = await _store.GetAsync(_relay, _owner, 86_400);
        var otherRelay = await _store.GetAsync(PublicIdentityId.New(), _owner, 86_400);

        sameRelay.Should().NotBeNull();
        otherRelay.Should().BeNull("credentials from another relay identity must not leak across");
    }

    [Test]
    public async Task Get_FiltersByOwnerAndRedemptionTime()
    {
        await _store.SaveAsync(_relay, _owner, Credential(86_400));

        (await _store.GetAsync(_relay, PublicIdentityId.New(), 86_400)).Should().BeNull();
        (await _store.GetAsync(_relay, _owner, 172_800)).Should().BeNull();
    }

    [Test]
    public async Task Save_SameKey_OverwritesCredential()
    {
        await _store.SaveAsync(_relay, _owner, Credential(86_400, fill: 0x11));
        await _store.SaveAsync(_relay, _owner, Credential(86_400, fill: 0x99));

        var loaded = await _store.GetAsync(_relay, _owner, 86_400);

        loaded.Should().NotBeNull();
        loaded!.Credential.Span.ToArray().Should().Equal(0x99, 0x33);
        using var db = _testDb.CreateNewContext();
        (await db.VaultAuthCredentials.CountAsync()).Should().Be(1);
    }
}
