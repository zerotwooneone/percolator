using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Application.Profiles;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Profiles;

[TestFixture]
public sealed class ProfileSecurityAndQueryTests
{
    private static readonly byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private ApplicationTestCryptoEngine _cryptoEngine = null!;
    private ProfileManager _profileManager = null!;
    private InMemoryPeerProfileRepository _profileRepo = null!;
    private StubBlobStorageService _blobStorage = null!;
    private FakeRelayDirectory _relayDirectory = null!;
    private PublicIdentityId _ownerId;
    private PeerProfileQueryService _queryService = null!;
    private PeerAvatarQueryService _avatarService = null!;

    [SetUp]
    public void SetUp()
    {
        _cryptoEngine = new ApplicationTestCryptoEngine();
        _profileManager = new ProfileManager(new TestProfileMetadataSerializer());
        _profileRepo = new InMemoryPeerProfileRepository();
        _blobStorage = new StubBlobStorageService();
        _relayDirectory = new FakeRelayDirectory();
        _ownerId = PublicIdentityId.New();
        _relayDirectory.AddEntry(new RelayDirectoryEntry(
            PublicIdentityId.New(),
            "Example Relay",
            RelayEndpoint.Create("percolator://relay.example.com").Value,
            false,
            new[] { _ownerId }));
        _queryService = new PeerProfileQueryService(
            _profileRepo, NullLogger<PeerProfileQueryService>.Instance);
        _avatarService = new PeerAvatarQueryService(
            _profileRepo, _blobStorage, _relayDirectory, NullLogger<PeerAvatarQueryService>.Instance);
    }

    [Test]
    public void EncryptProfile_AlwaysOutputs1040BytePackage_RegardlessOfMetadataSize()
    {
        using var profileKey = ProfileKey.Generate();

        // 1. Tiny metadata
        var tiny = new ProfileMetadata("A", null, null, 1);
        var tinyResult = _profileManager.EncryptProfile(tiny, profileKey, _cryptoEngine);
        tinyResult.IsSuccess.Should().BeTrue();
        tinyResult.Value.Ciphertext.Length.Should().Be(1040);

        // 2. Medium metadata
        var medium = new ProfileMetadata("Alice", new byte[50], "A long bio with description", 1);
        var medResult = _profileManager.EncryptProfile(medium, profileKey, _cryptoEngine);
        medResult.IsSuccess.Should().BeTrue();
        medResult.Value.Ciphertext.Length.Should().Be(1040);
    }

    [Test]
    public void DecryptProfile_WithMismatchedRevision_FailsTamperCheck()
    {
        using var profileKey = ProfileKey.Generate();
        var metadata = new ProfileMetadata("Alice", null, "Bio", Revision: 5);

        var encryptResult = _profileManager.EncryptProfile(metadata, profileKey, _cryptoEngine);
        encryptResult.IsSuccess.Should().BeTrue();

        // Attempt decrypt with wrong expected revision (e.g. 4 or 6)
        var decryptResult = _profileManager.DecryptProfile(encryptResult.Value, profileKey, _cryptoEngine, expectedRevision: 4);
        decryptResult.IsSuccess.Should().BeFalse();
        decryptResult.Error.Code.Should().BeOneOf("PROFILE_DECRYPT_FAILED", "REVISION_MISMATCH");

        // Decrypt with correct expected revision succeeds
        var validDecrypt = _profileManager.DecryptProfile(encryptResult.Value, profileKey, _cryptoEngine, expectedRevision: 5);
        validDecrypt.IsSuccess.Should().BeTrue();
        validDecrypt.Value.Revision.Should().Be(5);
    }

    [Test]
    public void ProfileWithAvatarReference_RoundtripsSuccessfully()
    {
        using var profileKey = ProfileKey.Generate();
        var avatarRef = new BlobReference
        {
            Id = new BlobId("test-avatar-blob"),
            CiphertextSha256 = new byte[32],
            EncryptionKey = new byte[32],
            BaseNonce = new byte[12],
            PlaintextSizeBytes = 1024,
            CiphertextSizeBytes = 1040,
            MimeType = "image/png",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7),
            StorageMode = BlobStorageMode.PublicRelayBlob
        };

        var metadata = new ProfileMetadata(
            DisplayName: "Bob",
            AvatarBytes: null,
            StatusBio: "Avatar tester",
            Revision: 2,
            AvatarReference: avatarRef);

        var encryptResult = _profileManager.EncryptProfile(metadata, profileKey, _cryptoEngine);
        encryptResult.IsSuccess.Should().BeTrue();

        var decryptResult = _profileManager.DecryptProfile(encryptResult.Value, profileKey, _cryptoEngine, expectedRevision: 2);
        decryptResult.IsSuccess.Should().BeTrue();
        var decrypted = decryptResult.Value;
        decrypted.DisplayName.Should().Be("Bob");
        decrypted.AvatarReference.Should().NotBeNull();
        decrypted.AvatarReference!.Id.Should().Be(avatarRef.Id);
        decrypted.AvatarReference.StorageMode.Should().Be(BlobStorageMode.PublicRelayBlob);
    }

    [Test]
    public async Task QueryService_RetrievesAndMapsProfilesCorrectly()
    {
        var ownerId = PublicIdentityId.New();
        var aliceId = PublicIdentityId.New();
        var bobId = PublicIdentityId.New();

        var aliceRecord = new PeerProfileRecord(
            ownerId,
            aliceId,
            "Alice",
            "Wonderland",
            null,
            1,
            DateTimeOffset.UtcNow);

        await _profileRepo.SaveAsync(aliceRecord);

        // Act Single
        var aliceRead = await _queryService.GetProfileAsync(ownerId, aliceId);
        aliceRead.Should().NotBeNull();
        aliceRead!.DisplayName.Should().Be("Alice");
        aliceRead.HasAvatar.Should().BeFalse();

        var bobRead = await _queryService.GetProfileAsync(ownerId, bobId);
        bobRead.Should().BeNull();

        // Act Batch
        var batch = await _queryService.GetProfilesAsync(ownerId, new[] { aliceId, bobId });
        batch.Should().ContainKey(aliceId);
        batch.Should().NotContainKey(bobId);
    }

    [Test]
    public async Task GetProfilesAsync_DedupesInputIds_AndDoesNotLeakAcrossOwners()
    {
        var ownerId = PublicIdentityId.New();
        var otherOwnerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();

        await _profileRepo.SaveAsync(new PeerProfileRecord(
            otherOwnerId, peerId, "OtherPersonaPeer", null, null, 1, DateTimeOffset.UtcNow));

        var batch = await _queryService.GetProfilesAsync(ownerId, new[] { peerId, peerId });

        batch.Should().BeEmpty();
    }

    [Test]
    public async Task GetAvatarAsync_CachedTrustedBlob_ReturnsPngBytes()
    {
        var peerId = PublicIdentityId.New();
        var png = PngBytes();
        await _profileRepo.SaveAsync(Record(_ownerId, peerId, AvatarRef("percolator://relay.example.com", png.Length)));
        _blobStorage.CachedResult = true;
        _blobStorage.NextDownloadResult = DomainResult<BlobDownloadResult>.Success(
            new BlobDownloadResult(new MemoryStream(png), "image/png", png.Length));

        var bytes = await _avatarService.GetAvatarAsync(_ownerId, peerId);

        bytes!.ToArray().Should().Equal(png);
        _blobStorage.DownloadCallCount.Should().Be(1);
    }

    [Test]
    public async Task GetAvatarAsync_CachedUntrustedRelayUri_ReturnsCachedBytes()
    {
        // Local presence implies prior trusted ingest or explicit consent via
        // FetchConsentedUntrustedAvatarAsync — endpoint trust gates network egress
        // (CheckUntrustedAvatarStatusAsync), never reads of bytes already on disk.
        var peerId = PublicIdentityId.New();
        var png = PngBytes();
        await _profileRepo.SaveAsync(Record(_ownerId, peerId, AvatarRef("percolator://untrusted.example.com", png.Length)));
        _blobStorage.CachedResult = true;
        _blobStorage.NextDownloadResult = DomainResult<BlobDownloadResult>.Success(
            new BlobDownloadResult(new MemoryStream(png), "image/png", png.Length));

        var bytes = await _avatarService.GetAvatarAsync(_ownerId, peerId);

        bytes!.ToArray().Should().Equal(png);
        _blobStorage.DownloadCallCount.Should().Be(1);
    }

    [Test]
    public async Task CheckUntrustedAvatarStatusAsync_UncachedUntrustedUri_RequiresConsent()
    {
        var peerId = PublicIdentityId.New();
        await _profileRepo.SaveAsync(Record(_ownerId, peerId, AvatarRef("percolator://untrusted.example.com")));
        _blobStorage.CachedResult = false;

        var status = await _avatarService.CheckUntrustedAvatarStatusAsync(_ownerId, peerId);

        status.RequiresConsent.Should().BeTrue();
        status.UntrustedEndpointUri.Should().Be(new Uri("percolator://untrusted.example.com"));
    }

    [Test]
    public async Task CheckUntrustedAvatarStatusAsync_CachedBlob_DoesNotRequireConsent()
    {
        var peerId = PublicIdentityId.New();
        await _profileRepo.SaveAsync(Record(_ownerId, peerId, AvatarRef("percolator://untrusted.example.com")));
        _blobStorage.CachedResult = true;

        var status = await _avatarService.CheckUntrustedAvatarStatusAsync(_ownerId, peerId);

        status.RequiresConsent.Should().BeFalse("a locally cached blob needs no network fetch, hence no consent");
        status.UntrustedEndpointUri.Should().BeNull();
    }

    [Test]
    public async Task CheckUntrustedAvatarStatusAsync_TrustedUncachedUri_DoesNotRequireConsent()
    {
        var peerId = PublicIdentityId.New();
        await _profileRepo.SaveAsync(Record(_ownerId, peerId, AvatarRef("percolator://relay.example.com")));
        _blobStorage.CachedResult = false;

        var status = await _avatarService.CheckUntrustedAvatarStatusAsync(_ownerId, peerId);

        status.RequiresConsent.Should().BeFalse("trusted (linked) relay endpoints may be fetched without consent");
        status.UntrustedEndpointUri.Should().BeNull();
    }

    [Test]
    public async Task GetAvatarAsync_EmptyRelayEndpointUri_ReturnsNullWithoutFetching()
    {
        var peerId = PublicIdentityId.New();
        var avatarRef = AvatarRef("percolator://relay.example.com") with { RelayEndpointUri = null };
        await _profileRepo.SaveAsync(Record(_ownerId, peerId, avatarRef));
        _blobStorage.CachedResult = true;

        var bytes = await _avatarService.GetAvatarAsync(_ownerId, peerId);

        bytes.Should().BeNull();
        _blobStorage.DownloadCallCount.Should().Be(0);
    }

    [Test]
    public async Task GetAvatarAsync_CacheMiss_ReturnsNullWithoutFetching()
    {
        var peerId = PublicIdentityId.New();
        await _profileRepo.SaveAsync(Record(_ownerId, peerId, AvatarRef("percolator://relay.example.com")));
        _blobStorage.CachedResult = false;

        var bytes = await _avatarService.GetAvatarAsync(_ownerId, peerId);

        bytes.Should().BeNull();
        _blobStorage.DownloadCallCount.Should().Be(0);
    }

    [Test]
    public async Task GetAvatarAsync_InlineAvatarInRevisionMatchingSnapshot_ReturnsBytes()
    {
        var peerId = PublicIdentityId.New();
        var png = PngBytes();
        await _profileRepo.SaveAsync(new PeerProfileRecord(
            _ownerId, peerId, "Peer", null, null, 3, DateTimeOffset.UtcNow));
        await _profileRepo.SaveSourceSnapshotAsync(new PeerProfileSourceSnapshot(
            _ownerId,
            peerId,
            "relay",
            ProfileSourceType.Relay,
            new ProfileMetadata("Peer", png, null, 3),
            BlindedProfileLocator.FromBytes(new byte[32]),
            DateTimeOffset.UtcNow));

        var bytes = await _avatarService.GetAvatarAsync(_ownerId, peerId);

        bytes!.ToArray().Should().Equal(png);
        _blobStorage.DownloadCallCount.Should().Be(0);
    }

    [Test]
    public async Task GetAvatarAsync_UncachedBlob_FallsBackToInlineSnapshotBytes()
    {
        var peerId = PublicIdentityId.New();
        var png = PngBytes();
        await _profileRepo.SaveAsync(Record(_ownerId, peerId, AvatarRef("percolator://relay.example.com"), revision: 3));
        _blobStorage.CachedResult = false;
        await _profileRepo.SaveSourceSnapshotAsync(new PeerProfileSourceSnapshot(
            _ownerId,
            peerId,
            "relay",
            ProfileSourceType.Relay,
            new ProfileMetadata("Peer", png, null, 3),
            BlindedProfileLocator.FromBytes(new byte[32]),
            DateTimeOffset.UtcNow));

        var bytes = await _avatarService.GetAvatarAsync(_ownerId, peerId);

        bytes!.ToArray().Should().Equal(png);
        _blobStorage.DownloadCallCount.Should().Be(0);
    }

    [Test]
    public async Task GetAvatarAsync_AbsentProfile_ReturnsNull()
    {
        var bytes = await _avatarService.GetAvatarAsync(_ownerId, PublicIdentityId.New());
        bytes.Should().BeNull();
    }

    [Test]
    public async Task GetAvatarAsync_OversizedPlaintextSize_SkipsDownload()
    {
        var peerId = PublicIdentityId.New();
        await _profileRepo.SaveAsync(Record(_ownerId, peerId,
            AvatarRef("percolator://relay.example.com", plaintextSize: 600 * 1024)));
        _blobStorage.CachedResult = true;

        var bytes = await _avatarService.GetAvatarAsync(_ownerId, peerId);

        bytes.Should().BeNull();
        _blobStorage.DownloadCallCount.Should().Be(0);
    }

    [Test]
    public async Task GetAvatarAsync_OversizedContentLength_ReturnsNull()
    {
        var peerId = PublicIdentityId.New();
        await _profileRepo.SaveAsync(Record(_ownerId, peerId, AvatarRef("percolator://relay.example.com")));
        _blobStorage.CachedResult = true;
        _blobStorage.NextDownloadResult = DomainResult<BlobDownloadResult>.Success(
            new BlobDownloadResult(new MemoryStream(new byte[64]), "image/png", 600 * 1024));

        var bytes = await _avatarService.GetAvatarAsync(_ownerId, peerId);

        bytes.Should().BeNull();
    }

    private static byte[] PngBytes(int length = 64)
    {
        var bytes = new byte[length];
        PngMagic.CopyTo(bytes, 0);
        return bytes;
    }

    private static PeerProfileRecord Record(
        PublicIdentityId ownerId, PublicIdentityId peerId, BlobReference avatarRef, uint revision = 1) =>
        new(ownerId, peerId, "Peer", null, avatarRef, revision, DateTimeOffset.UtcNow);

    private static BlobReference AvatarRef(string relayEndpointUri, long plaintextSize = 64) => new()
    {
        Id = new BlobId(Guid.NewGuid().ToString("N")),
        CiphertextSha256 = new byte[32],
        EncryptionKey = new byte[32],
        BaseNonce = new byte[12],
        PlaintextSizeBytes = plaintextSize,
        CiphertextSizeBytes = plaintextSize + 16,
        MimeType = "image/png",
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7),
        StorageMode = BlobStorageMode.PublicRelayBlob,
        RelayEndpointUri = relayEndpointUri
    };
}
