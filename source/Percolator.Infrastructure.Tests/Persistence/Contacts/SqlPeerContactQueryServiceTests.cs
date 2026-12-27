namespace Percolator.Infrastructure.Tests.Persistence.Contacts;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Application.Ports;
using Percolator.Domain.Security;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public class SqlPeerContactQueryServiceTests
{
    private SqliteTestDb _testDb = null!;
    private SqlitePeerContactRepository _repository = null!;
    private SqlPeerContactQueryService _queryService = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repository = new SqlitePeerContactRepository(_testDb.ContextFactory);
        _queryService = new SqlPeerContactQueryService(_testDb.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    [Test]
    public async Task GetContacts_ProjectsSummaryList()
    {
        // Arrange
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var peer1 = Domain.Identities.PublicIdentityId.New();
        var peer2 = Domain.Identities.PublicIdentityId.New();

        var contact1 = PeerContact.Rehydrate(
            ownerId, peer1, ContactNickname.Create("Bob", peer1),
            PeerTrustLevel.Verified, ContactState.Active,
            DateTimeOffset.UtcNow, lastSeenAtUtc: DateTimeOffset.UtcNow,
            primaryPublicKey: null);

        var contact2 = PeerContact.Rehydrate(
            ownerId, peer2, ContactNickname.Create("Charlie", peer2),
            PeerTrustLevel.Tofu, ContactState.PendingApproval,
            DateTimeOffset.UtcNow, lastSeenAtUtc: null,
            primaryPublicKey: null);

        await _repository.SaveAsync(contact1);
        await _repository.SaveAsync(contact2);

        // Act
        var summaries = await _queryService.GetContactSummariesAsync(ownerId);

        // Assert
        summaries.Should().HaveCount(2);
        summaries.Should().Contain(s => s.DisplayName == "Bob" && s.IsOnline);
        summaries.Should().Contain(s => s.DisplayName == "Charlie" && !s.IsOnline);
    }

    [Test]
    public async Task GetPeerVerification_NoPin_ReturnsDefaultsWithoutSafetyNumber()
    {
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var peerId = Domain.Identities.PublicIdentityId.New();

        var model = await _queryService.GetPeerVerificationAsync(ownerId, peerId);

        model.PeerId.Should().Be(peerId);
        model.PinnedPublicKey.Should().BeNull();
        model.VerificationStatus.Should().Be(IdentityVerificationStatus.Default);
        model.NeedsApproval.Should().BeFalse();
        model.VerifiedAtUtc.Should().BeNull();
        model.FormattedSafetyNumber.Should().BeNull();
    }

    [Test]
    public async Task GetPeerVerification_PinButNoOwnerKey_ReturnsPinStateNoSafetyNumber()
    {
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var peerId = Domain.Identities.PublicIdentityId.New();
        var pinnedKey = Enumerable.Range(0, 32).Select(i => (byte)(i + 1)).ToArray();

        await using (var db = _testDb.CreateNewContext())
        {
            db.PeerIdentityKeyPins.Add(new PeerIdentityKeyPinEntity
            {
                OwnerIdentityId = ownerId.Value,
                PeerIdentityId = peerId.Value,
                IdentityPublicKey = pinnedKey,
                PinnedAtUtc = DateTimeOffset.UtcNow,
                VerificationStatus = (int)IdentityVerificationStatus.Unverified,
                NeedsApproval = true
            });
            await db.SaveChangesAsync();
        }

        var model = await _queryService.GetPeerVerificationAsync(ownerId, peerId);

        model.PinnedPublicKey.Should().NotBeNull();
        model.PinnedPublicKey!.Span.ToArray().Should().Equal(pinnedKey);
        model.VerificationStatus.Should().Be(IdentityVerificationStatus.Unverified);
        model.NeedsApproval.Should().BeTrue();
        model.FormattedSafetyNumber.Should().BeNull(
            "no owner identity key exists — a fingerprint cannot be computed");
    }

    [Test]
    public async Task GetPeerVerification_BothKeys_ComputesFormatted60DigitNumber()
    {
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var peerId = Domain.Identities.PublicIdentityId.New();
        var ownerKeyBytes = Enumerable.Range(0, 32).Select(i => (byte)(i + 40)).ToArray();
        var peerKeyBytes = Enumerable.Range(0, 32).Select(i => (byte)(i + 80)).ToArray();

        await using (var db = _testDb.CreateNewContext())
        {
            db.VaultIdentityKeys.Add(new VaultIdentityKeyEntity
            {
                Id = ownerId.Value,
                PrivateKey = Enumerable.Range(0, 32).Select(i => (byte)(i + 120)).ToArray(),
                PublicKey = ownerKeyBytes,
                ProfileKey = Enumerable.Range(0, 32).Select(i => (byte)(i + 160)).ToArray(),
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            db.PeerIdentityKeyPins.Add(new PeerIdentityKeyPinEntity
            {
                OwnerIdentityId = ownerId.Value,
                PeerIdentityId = peerId.Value,
                IdentityPublicKey = peerKeyBytes,
                PinnedAtUtc = DateTimeOffset.UtcNow,
                VerificationStatus = (int)IdentityVerificationStatus.Verified,
                NeedsApproval = false,
                VerifiedAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var model = await _queryService.GetPeerVerificationAsync(ownerId, peerId);

        model.VerificationStatus.Should().Be(IdentityVerificationStatus.Verified);
        model.VerifiedAtUtc.Should().NotBeNull();
        model.FormattedSafetyNumber.Should().NotBeNull();

        var expectedRaw = SafetyNumberGenerator.Compute60DigitFingerprint(
            ownerId,
            Domain.Identities.ValueObjects.IdentityKey.FromSpan(ownerKeyBytes),
            peerId,
            Domain.Identities.ValueObjects.IdentityKey.FromSpan(peerKeyBytes));
        var expected = SafetyNumberGenerator.FormatSafetyNumberBlocks(expectedRaw);
        model.FormattedSafetyNumber.Should().Be(expected);
        model.FormattedSafetyNumber!.Where(char.IsDigit).Should().HaveCount(60);
    }
}
