using Percolator.PluginSdk.Profiles;

namespace Percolator.Infrastructure.Tests.Persistence.Relay;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public class SqlitePeerMailboxRoutingRepositoryTests
{
    private SqliteTestDb _testDb = null!;
    private SqlitePeerMailboxRoutingRepository _repository = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repository = new SqlitePeerMailboxRoutingRepository(_testDb.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    [Test]
    public async Task UpdateRouting_PersistsEndpoint()
    {
        // Arrange
        var localOwnerId = Domain.Identities.PublicIdentityId.New();
        var peerId = Domain.Identities.PublicIdentityId.New();
        var relayIdentityId = Domain.Identities.PublicIdentityId.New();
        var deliveryToken = DeliveryToken.FromSpan(new byte[16]);
        var relayEndpoint = RelayEndpoint.Parse("percolator://relay.example.com:8443");
        var now = DateTimeOffset.UtcNow;

        var capability = new PeerMailboxRoutingCapability(
            localOwnerId,
            peerId,
            relayIdentityId,
            deliveryToken,
            relayEndpoint,
            LastObservedAtUtc: now);

        // Act - Save capability
        await _repository.SaveAsync(capability);

        // Assert - Get best route
        var route = await _repository.GetBestRouteAsync(localOwnerId, peerId, now);
        route.Should().NotBeNull();
        route!.LocalOwnerIdentityId.Should().Be(localOwnerId);
        route.PeerIdentityId.Should().Be(peerId);
        route.RelayIdentityId.Should().Be(relayIdentityId);
        route.RelayEndpoint.Should().Be(relayEndpoint);

        // Act - Record backpressure
        await _repository.RecordBackpressureAsync(localOwnerId, peerId, relayIdentityId, TimeSpan.FromMinutes(10), now);

        // Assert - Backpressured route is not returned as best route during cooldown
        var bestDuringCooldown = await _repository.GetBestRouteAsync(localOwnerId, peerId, now);
        bestDuringCooldown.Should().BeNull();

        // But is available after cooldown
        var bestAfterCooldown = await _repository.GetBestRouteAsync(localOwnerId, peerId, now.AddMinutes(11));
        bestAfterCooldown.Should().NotBeNull();

        // Record success clears backpressure
        await _repository.RecordSuccessAsync(localOwnerId, peerId, relayIdentityId, now.AddMinutes(12));
        var bestAfterSuccess = await _repository.GetBestRouteAsync(localOwnerId, peerId, now.AddMinutes(12));
        bestAfterSuccess.Should().NotBeNull();
        bestAfterSuccess!.BackpressureCooldownUntilUtc.Should().BeNull();
    }

    [Test]
    public async Task GetRoutesForPeerAsync_WhenSavedUnderDifferentOwner_ReturnsEmpty()
    {
        // Arrange: Persona A saves Bob's UAK on Relay1 — Persona B must not see it.
        var personaA = Domain.Identities.PublicIdentityId.New();
        var personaB = Domain.Identities.PublicIdentityId.New();
        var bob = Domain.Identities.PublicIdentityId.New();
        var relay1 = Domain.Identities.PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;

        await _repository.SaveAsync(new PeerMailboxRoutingCapability(
            personaA,
            bob,
            relay1,
            DeliveryToken.FromSpan(new byte[16]),
            RelayEndpoint.Parse("percolator://relay.example.com:8443"),
            LastObservedAtUtc: now));

        // Act / Assert: zero cross-persona leakage
        (await _repository.GetByPeerIdAsync(personaB, bob)).Should().BeNull();
        (await _repository.GetRoutesForPeerAsync(personaB, bob)).Should().BeEmpty();
        (await _repository.GetBestRouteAsync(personaB, bob, now)).Should().BeNull();
        (await ((IPeerMailboxRoutingRepository)_repository).GetRouteForExchangeAsync(personaB, bob, relay1, now)).Should().BeNull();

        // Persona A still resolves the route.
        (await _repository.GetByPeerIdAsync(personaA, bob)).Should().NotBeNull();
        (await ((IPeerMailboxRoutingRepository)_repository).GetRouteForExchangeAsync(personaA, bob, relay1, now)).Should().NotBeNull();
    }

    [Test]
    public async Task GetRouteForExchangeAsync_WhenSamePeerOnDifferentRelay_ReturnsOnlyMatchingRelay()
    {
        var owner = Domain.Identities.PublicIdentityId.New();
        var bob = Domain.Identities.PublicIdentityId.New();
        var relay1 = Domain.Identities.PublicIdentityId.New();
        var relay2 = Domain.Identities.PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;

        await _repository.SaveAsync(new PeerMailboxRoutingCapability(
            owner, bob, relay1, DeliveryToken.FromSpan(new byte[16]),
            RelayEndpoint.Parse("percolator://relay1.example.com:8443"), LastObservedAtUtc: now));
        await _repository.SaveAsync(new PeerMailboxRoutingCapability(
            owner, bob, relay2, DeliveryToken.FromSpan(new byte[16]),
            RelayEndpoint.Parse("percolator://relay2.example.com:8443"), LastObservedAtUtc: now));

        var route = await ((IPeerMailboxRoutingRepository)_repository).GetRouteForExchangeAsync(owner, bob, relay1, now);
        route.Should().NotBeNull();
        route!.RelayIdentityId.Should().Be(relay1);
        route.RelayEndpoint.Should().Be(RelayEndpoint.Parse("percolator://relay1.example.com:8443"));
    }

    [Test]
    public async Task SaveAsync_WhenRelayEndpointPortChanges_UpdatesSameRelayIdentityRow()
    {
        // The PK is (Owner, Peer, RelayIdentityId) — a relay host/port update must not orphan the route.
        var owner = Domain.Identities.PublicIdentityId.New();
        var bob = Domain.Identities.PublicIdentityId.New();
        var relay = Domain.Identities.PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;

        await _repository.SaveAsync(new PeerMailboxRoutingCapability(
            owner, bob, relay, DeliveryToken.FromSpan(new byte[16]),
            RelayEndpoint.Parse("percolator://relay.example.com:8443"), LastObservedAtUtc: now));

        var updatedEndpoint = RelayEndpoint.Parse("percolator://relay.example.com:9443");
        await _repository.SaveAsync(new PeerMailboxRoutingCapability(
            owner, bob, relay, DeliveryToken.FromSpan(new byte[16]),
            updatedEndpoint, LastObservedAtUtc: now.AddMinutes(1)));

        var routes = await _repository.GetRoutesForPeerAsync(owner, bob);
        routes.Should().HaveCount(1);
        routes[0].RelayEndpoint.Should().Be(updatedEndpoint);
        routes[0].LastObservedAtUtc.Should().Be(now.AddMinutes(1));
    }
}
