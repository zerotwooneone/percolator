namespace Percolator.Infrastructure.Tests.Persistence.Vault;

using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public class SqlitePeerProfileRepositoryTests
{
    private SqliteTestDb _testDb = null!;
    private SqlitePeerProfileRepository _repository = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repository = new SqlitePeerProfileRepository(_testDb.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    private static BlobReference CreateAvatarReference() => new()
    {
        Id = new BlobId("abcd1234"),
        CiphertextSha256 = new byte[] { 0x01, 0x02 },
        EncryptionKey = new byte[] { 0x03 },
        BaseNonce = new byte[] { 0x04, 0x05, 0x06 },
        PlaintextSizeBytes = 1234,
        CiphertextSizeBytes = 1400,
        MimeType = "image/png",
        ExpiresAtUtc = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero),
        StorageMode = BlobStorageMode.RelayHosted,
        RelayEndpointUri = "percolator://relay.example.test:5001",
        BlurHash = "LEHV6nWB2yk8",
        InlineThumbnail = new byte[] { 0x09 },
        Waveform = new byte[] { 0x0A },
        Width = 640,
        Height = 480,
        DurationSeconds = 12
    };

    [Test]
    public async Task SaveAndLoad_PreservesProfileRecordWithAvatarReference()
    {
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();
        var avatarRef = CreateAvatarReference();
        var updatedAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

        var record = new PeerProfileRecord(ownerId, peerId, "Alice", "bio text", avatarRef, 7, updatedAt);
        await _repository.SaveAsync(record);

        var newRepo = new SqlitePeerProfileRepository(_testDb.ContextFactory);
        var loaded = await newRepo.GetByPeerIdAsync(ownerId, peerId);

        loaded.Should().NotBeNull();
        loaded!.DisplayName.Should().Be("Alice");
        loaded.StatusBio.Should().Be("bio text");
        loaded.Revision.Should().Be(7u);
        loaded.UpdatedAtUtc.Should().Be(updatedAt);

        loaded.AvatarReference.Should().NotBeNull();
        var actual = loaded.AvatarReference!;
        actual.Id.Should().Be(avatarRef.Id);
        actual.CiphertextSha256.Should().Equal(avatarRef.CiphertextSha256);
        actual.EncryptionKey.Should().Equal(avatarRef.EncryptionKey);
        actual.BaseNonce.Should().Equal(avatarRef.BaseNonce);
        actual.PlaintextSizeBytes.Should().Be(avatarRef.PlaintextSizeBytes);
        actual.CiphertextSizeBytes.Should().Be(avatarRef.CiphertextSizeBytes);
        actual.MimeType.Should().Be(avatarRef.MimeType);
        actual.ExpiresAtUtc.ToUnixTimeSeconds().Should().Be(avatarRef.ExpiresAtUtc.ToUnixTimeSeconds());
        actual.StorageMode.Should().Be(avatarRef.StorageMode);
        actual.RelayEndpointUri.Should().Be(avatarRef.RelayEndpointUri);
        actual.BlurHash.Should().Be(avatarRef.BlurHash);
        actual.InlineThumbnail.Should().Equal(avatarRef.InlineThumbnail);
        actual.Waveform.Should().Equal(avatarRef.Waveform);
        actual.Width.Should().Be(avatarRef.Width);
        actual.Height.Should().Be(avatarRef.Height);
        actual.DurationSeconds.Should().Be(avatarRef.DurationSeconds);
    }

    [Test]
    public async Task SaveAndLoad_PreservesNullOptionalFields()
    {
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();

        var record = new PeerProfileRecord(ownerId, peerId, "Bob", null, null, 0, DateTimeOffset.UtcNow);
        await _repository.SaveAsync(record);

        var loaded = await _repository.GetByPeerIdAsync(ownerId, peerId);

        loaded.Should().NotBeNull();
        loaded!.DisplayName.Should().Be("Bob");
        loaded.StatusBio.Should().BeNull();
        loaded.AvatarReference.Should().BeNull();
        loaded.Revision.Should().Be(0u);
    }

    [Test]
    public async Task SaveAndLoadSourceSnapshot_PreservesFullMetadata()
    {
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();
        var locator = BlindedProfileLocator.FromSpan(Enumerable.Repeat((byte)0xCC, 32).ToArray());
        var observedAt = new DateTimeOffset(2026, 12, 24, 9, 30, 0, TimeSpan.Zero);

        var metadata = new ProfileMetadata(
            "Alice",
            new byte[] { 0xAA, 0xBB },
            "snapshot bio",
            11,
            CreateAvatarReference());

        var snapshot = new PeerProfileSourceSnapshot(
            ownerId,
            peerId,
            "percolator://relay.example.test:5001",
            ProfileSourceType.Relay,
            metadata,
            locator,
            observedAt);

        await _repository.SaveSourceSnapshotAsync(snapshot);

        var newRepo = new SqlitePeerProfileRepository(_testDb.ContextFactory);
        var snapshots = await newRepo.GetSourceSnapshotsAsync(ownerId, peerId);

        snapshots.Should().HaveCount(1);
        var loaded = snapshots[0];
        loaded.SourceEndpoint.Should().Be("percolator://relay.example.test:5001");
        loaded.SourceType.Should().Be(ProfileSourceType.Relay);
        loaded.LastObservedAtUtc.Should().Be(observedAt);
        loaded.BlindedLocator.Span.SequenceEqual(locator.Span).Should().BeTrue();

        loaded.Metadata.DisplayName.Should().Be("Alice");
        loaded.Metadata.AvatarBytes.Should().Equal(new byte[] { 0xAA, 0xBB });
        loaded.Metadata.StatusBio.Should().Be("snapshot bio");
        loaded.Metadata.Revision.Should().Be(11u);
        loaded.Metadata.AvatarReference.Should().NotBeNull();
        loaded.Metadata.AvatarReference!.Id.Should().Be(CreateAvatarReference().Id);
        loaded.Metadata.AvatarReference.RelayEndpointUri.Should().Be("percolator://relay.example.test:5001");
    }

    [Test]
    public async Task GetByPeerIdsAsync_ReturnsMatchingRecordsOnly_AndScopesToOwner()
    {
        var ownerId = PublicIdentityId.New();
        var otherOwnerId = PublicIdentityId.New();
        var peerA = PublicIdentityId.New();
        var peerB = PublicIdentityId.New();
        var peerC = PublicIdentityId.New();

        await _repository.SaveAsync(new PeerProfileRecord(ownerId, peerA, "A", null, null, 1, DateTimeOffset.UtcNow));
        await _repository.SaveAsync(new PeerProfileRecord(ownerId, peerB, "B", "bio-b", null, 2, DateTimeOffset.UtcNow));
        // Same peer id under a different owner must not leak into the result.
        await _repository.SaveAsync(new PeerProfileRecord(otherOwnerId, peerC, "C-other", null, null, 3, DateTimeOffset.UtcNow));

        var result = await _repository.GetByPeerIdsAsync(ownerId, new[] { peerA, peerB, peerC });

        result.Should().HaveCount(2);
        result[peerA].DisplayName.Should().Be("A");
        result[peerB].DisplayName.Should().Be("B");
        result[peerB].StatusBio.Should().Be("bio-b");
        result.Should().NotContainKey(peerC);
    }

    [Test]
    public async Task GetByPeerIdsAsync_EmptyInput_ReturnsEmptyDictionary()
    {
        var result = await _repository.GetByPeerIdsAsync(PublicIdentityId.New(), Array.Empty<PublicIdentityId>());

        result.Should().BeEmpty();
    }

    [Test]
    public async Task SaveAndLoadSourceSnapshot_AbsentOptionalMetadata_PreservesNulls()
    {
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();
        var locator = BlindedProfileLocator.FromSpan(Enumerable.Repeat((byte)0xDD, 32).ToArray());

        var metadata = new ProfileMetadata("Bob", null, null, 0, null);
        var snapshot = new PeerProfileSourceSnapshot(
            ownerId,
            peerId,
            "percolator://relay2.example.test:5002",
            ProfileSourceType.Relay,
            metadata,
            locator,
            DateTimeOffset.UtcNow);

        await _repository.SaveSourceSnapshotAsync(snapshot);

        var snapshots = await _repository.GetSourceSnapshotsAsync(ownerId, peerId);

        snapshots.Should().HaveCount(1);
        var loaded = snapshots[0].Metadata;
        loaded.DisplayName.Should().Be("Bob");
        loaded.AvatarBytes.Should().BeNull();
        loaded.StatusBio.Should().BeNull();
        loaded.Revision.Should().Be(0u);
        loaded.AvatarReference.Should().BeNull();
    }
}
