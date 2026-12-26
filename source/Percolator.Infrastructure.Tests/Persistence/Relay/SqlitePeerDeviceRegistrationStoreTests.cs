namespace Percolator.Infrastructure.Tests.Persistence.Relay;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public class SqlitePeerDeviceRegistrationStoreTests
{
    private SqliteTestDb _testDb = null!;
    private SqlitePeerDeviceRegistrationStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _store = new SqlitePeerDeviceRegistrationStore(_testDb.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    [Test]
    public async Task Upsert_ThenGetDeviceMap_ReturnsRegisteredDevices()
    {
        var owner = Domain.Identities.PublicIdentityId.New();
        var peer = Domain.Identities.PublicIdentityId.New();
        var relay = Domain.Identities.PublicIdentityId.New();

        await _store.UpsertAsync(owner, peer, relay, DeviceId.Primary, new RegistrationId(42u));
        await _store.UpsertAsync(owner, peer, relay, new DeviceId(2), new RegistrationId(77u));

        var map = await _store.GetDeviceMapAsync(owner, peer, relay);

        map.Should().HaveCount(2);
        map[DeviceId.Primary].Should().Be(new RegistrationId(42u));
        map[new DeviceId(2)].Should().Be(new RegistrationId(77u));
    }

    [Test]
    public async Task Upsert_SameDeviceTwice_OverwritesRegistrationId()
    {
        var owner = Domain.Identities.PublicIdentityId.New();
        var peer = Domain.Identities.PublicIdentityId.New();
        var relay = Domain.Identities.PublicIdentityId.New();

        await _store.UpsertAsync(owner, peer, relay, DeviceId.Primary, new RegistrationId(42u));
        await _store.UpsertAsync(owner, peer, relay, DeviceId.Primary, new RegistrationId(99u));

        var map = await _store.GetDeviceMapAsync(owner, peer, relay);
        map.Should().HaveCount(1);
        map[DeviceId.Primary].Should().Be(new RegistrationId(99u));
    }

    [Test]
    public async Task GetDeviceMapAsync_WhenRegisteredUnderDifferentOwner_ReturnsEmpty()
    {
        // Persona A learns Bob's device set on Relay1 — Persona B must not see it.
        var personaA = Domain.Identities.PublicIdentityId.New();
        var personaB = Domain.Identities.PublicIdentityId.New();
        var bob = Domain.Identities.PublicIdentityId.New();
        var relay = Domain.Identities.PublicIdentityId.New();

        await _store.UpsertAsync(personaA, bob, relay, DeviceId.Primary, new RegistrationId(42u));

        (await _store.GetDeviceMapAsync(personaB, bob, relay)).Should().BeEmpty();
        (await _store.GetDeviceMapAsync(personaA, bob, relay)).Should().ContainKey(DeviceId.Primary);
    }

    [Test]
    public async Task GetDeviceMapAsync_WhenRegisteredUnderDifferentRelay_ReturnsEmpty()
    {
        var owner = Domain.Identities.PublicIdentityId.New();
        var bob = Domain.Identities.PublicIdentityId.New();
        var relay1 = Domain.Identities.PublicIdentityId.New();
        var relay2 = Domain.Identities.PublicIdentityId.New();

        await _store.UpsertAsync(owner, bob, relay1, DeviceId.Primary, new RegistrationId(42u));

        (await _store.GetDeviceMapAsync(owner, bob, relay2)).Should().BeEmpty();
        (await _store.GetDeviceMapAsync(owner, bob, relay1)).Should().ContainKey(DeviceId.Primary);
    }

    [Test]
    public async Task RemoveAsync_RemovesOnlyScopedDevice()
    {
        var owner = Domain.Identities.PublicIdentityId.New();
        var bob = Domain.Identities.PublicIdentityId.New();
        var relay1 = Domain.Identities.PublicIdentityId.New();
        var relay2 = Domain.Identities.PublicIdentityId.New();

        await _store.UpsertAsync(owner, bob, relay1, DeviceId.Primary, new RegistrationId(1u));
        await _store.UpsertAsync(owner, bob, relay1, new DeviceId(2), new RegistrationId(2u));
        await _store.UpsertAsync(owner, bob, relay2, DeviceId.Primary, new RegistrationId(3u));

        await _store.RemoveAsync(owner, bob, relay1, DeviceId.Primary);

        var relay1Map = await _store.GetDeviceMapAsync(owner, bob, relay1);
        relay1Map.Should().HaveCount(1);
        relay1Map.Should().ContainKey(new DeviceId(2));

        var relay2Map = await _store.GetDeviceMapAsync(owner, bob, relay2);
        relay2Map.Should().HaveCount(1);
        relay2Map[DeviceId.Primary].Should().Be(new RegistrationId(3u));
    }
}
