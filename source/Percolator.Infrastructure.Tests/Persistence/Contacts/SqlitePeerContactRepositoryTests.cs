namespace Percolator.Infrastructure.Tests.Persistence.Contacts;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public class SqlitePeerContactRepositoryTests
{
    private SqliteTestDb _testDb = null!;
    private SqlitePeerContactRepository _repository = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repository = new SqlitePeerContactRepository(_testDb.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    [Test]
    public async Task SaveContact_UpdatesTrustLevelAndTimestamps()
    {
        // Arrange
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var peerId = Domain.Identities.PublicIdentityId.New();
        var nickname = ContactNickname.Create("Alice", peerId);

        var contact = PeerContact.Rehydrate(
            ownerId,
            peerId,
            nickname,
            PeerTrustLevel.Tofu,
            ContactState.Active,
            DateTimeOffset.UtcNow.AddDays(-1),
            lastSeenAtUtc: null,
            primaryPublicKey: null);

        // Act - Save new contact
        await _repository.SaveAsync(contact);

        var retrieved = await _repository.GetByPeerIdAsync(ownerId, peerId);
        retrieved.Should().NotBeNull();
        retrieved!.TrustLevel.Should().Be(PeerTrustLevel.Tofu);
        retrieved.Nickname.Value.Should().Be("Alice");

        // Act - Update trust level to Verified and add last seen
        var now = DateTimeOffset.UtcNow;
        var updatedContact = PeerContact.Rehydrate(
            ownerId,
            peerId,
            nickname,
            PeerTrustLevel.Verified,
            ContactState.Active,
            contact.CreatedAtUtc,
            lastSeenAtUtc: now,
            primaryPublicKey: null);

        await _repository.SaveAsync(updatedContact);

        // Assert - Reload through factory-created contexts
        var newRepo = new SqlitePeerContactRepository(_testDb.ContextFactory);
        var reloaded = await newRepo.GetByPeerIdAsync(ownerId, peerId);

        reloaded.Should().NotBeNull();
        reloaded!.TrustLevel.Should().Be(PeerTrustLevel.Verified);
        reloaded.LastSeenAtUtc.Should().BeCloseTo(now, TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task SaveAsync_ConcurrentSaves_SamePeerKey_Converge()
    {
        // Two simultaneous saves of the same (OwnerIdentityId, RemotePeerId) key —
        // whichever loses the insert race retries once through the update branch
        // (REPO-010).
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var peerId = Domain.Identities.PublicIdentityId.New();
        var nickname = ContactNickname.Create("Alice", peerId);

        var contact = PeerContact.Rehydrate(
            ownerId,
            peerId,
            nickname,
            PeerTrustLevel.Tofu,
            ContactState.Active,
            DateTimeOffset.UtcNow.AddDays(-1),
            lastSeenAtUtc: null,
            primaryPublicKey: null);

        var secondRepo = new SqlitePeerContactRepository(_testDb.ContextFactory);
        await Task.WhenAll(
            _repository.SaveAsync(contact),
            secondRepo.SaveAsync(contact));

        var loaded = await _repository.GetByPeerIdAsync(ownerId, peerId);
        loaded.Should().NotBeNull();
        loaded!.TrustLevel.Should().Be(PeerTrustLevel.Tofu);
    }
}
