// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.PluginSdk;

namespace Percolator.Desktop.Tests.Common.Services;

[TestFixture]
public sealed class GroupAvatarCacheTests
{
    private static readonly ChannelId Channel = ChannelId.New();
    private static readonly RelayEndpoint TrustedEndpoint =
        RelayEndpoint.Parse("percolator://relay.test:5100");
    private static readonly byte[] SerializedRefA = SHA256.HashData(new byte[] { 0xA1 });
    private static readonly byte[] SerializedRefB = SHA256.HashData(new byte[] { 0xB2 });
    private static readonly byte[] PngA = { 0x89, 0x50, 0x4E, 0x47, 0x01 };
    private static readonly byte[] PngB = { 0x89, 0x50, 0x4E, 0x47, 0x02 };

    private Mock<IGroupProfileQueryService> _profileQuery = null!;
    private Mock<IGroupAvatarReferenceSerializer> _serializer = null!;
    private Mock<IBlobStorageService> _blobStorage = null!;
    private Mock<ICurrentPersonaService> _currentPersona = null!;
    private Mock<IRelayDirectory> _relayDirectory = null!;
    private GroupAvatarCache _cache = null!;

    [SetUp]
    public void SetUp()
    {
        _profileQuery = new Mock<IGroupProfileQueryService>();
        _serializer = new Mock<IGroupAvatarReferenceSerializer>();
        _blobStorage = new Mock<IBlobStorageService>();
        _currentPersona = new Mock<ICurrentPersonaService>();
        _relayDirectory = new Mock<IRelayDirectory>();
        _relayDirectory
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<RelayDirectoryEntry>());

        var provider = new ServiceCollection()
            .AddSingleton(_profileQuery.Object)
            .AddSingleton(_serializer.Object)
            .AddSingleton(_blobStorage.Object)
            .AddSingleton(_currentPersona.Object)
            .AddSingleton(_relayDirectory.Object)
            .BuildServiceProvider();
        _cache = new GroupAvatarCache(provider.GetRequiredService<IServiceScopeFactory>());

        _serializer
            .Setup(s => s.Deserialize(It.IsAny<ReadOnlyMemory<byte>>()))
            .Returns(DomainResult<BlobReference>.Success(new BlobReference
            {
                Id = new BlobId("deadbeef"),
                CiphertextSha256 = new byte[32],
                EncryptionKey = new byte[32],
                BaseNonce = new byte[12],
                PlaintextSizeBytes = 5,
                CiphertextSizeBytes = 21,
                MimeType = "image/png",
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(1),
                StorageMode = BlobStorageMode.RelayHosted,
                RelayEndpointUri = TrustedEndpoint.Value,
            }));
    }

    [TearDown]
    public void TearDown() => _cache.Dispose();

    private void GivenProfile(GroupAvatarState avatar)
    {
        _profileQuery
            .Setup(q => q.GetGroupProfileAsync(Channel, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroupProfileReadModel(
                Channel, "Group", null, avatar, null, Array.Empty<GroupMemberReadModel>(), TrustedEndpoint));
    }

    private void GivenDownload(byte[] png)
    {
        // Fresh stream per call — the cache disposes ContentStream after reading.
        _blobStorage
            .Setup(b => b.DownloadBlobAsync(
                It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => DomainResult<BlobDownloadResult>.Success(
                new BlobDownloadResult(new MemoryStream(png), "image/png", png.Length)));
    }

    private static string HintFor(byte[] serializedRef) =>
        Convert.ToHexString(SHA256.HashData(serializedRef))[..16];

    [Test]
    public async Task GetAvatarAsync_MatchingHint_SkipsProfileQueryAndBlobIO()
    {
        GivenProfile(new GroupAvatarState.Custom(
            new EncryptedGroupAvatar(SerializedRefA, 5, "image/png", 32, 32)));
        GivenDownload(PngA);

        var first = await _cache.GetAvatarAsync(Channel, HintFor(SerializedRefA));
        var second = await _cache.GetAvatarAsync(Channel, HintFor(SerializedRefA));

        first.Should().Equal(PngA);
        second.Should().Equal(PngA);
        _profileQuery.Verify(
            q => q.GetGroupProfileAsync(It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _blobStorage.Verify(
            b => b.DownloadBlobAsync(It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task GetAvatarAsync_NewHintSameReference_ReturnsCachedBytesWithoutRedownload()
    {
        GivenProfile(new GroupAvatarState.Custom(
            new EncryptedGroupAvatar(SerializedRefA, 5, "image/png", 32, 32)));
        GivenDownload(PngA);

        await _cache.GetAvatarAsync(Channel, "stale-hint");
        var result = await _cache.GetAvatarAsync(Channel, HintFor(SerializedRefA));

        result.Should().Equal(PngA);
        _blobStorage.Verify(
            b => b.DownloadBlobAsync(It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task GetAvatarAsync_ChangedReference_Redownloads()
    {
        var serialized = SerializedRefA;
        _profileQuery
            .Setup(q => q.GetGroupProfileAsync(Channel, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new GroupProfileReadModel(
                Channel, "Group", null,
                new GroupAvatarState.Custom(new EncryptedGroupAvatar(serialized, 5, "image/png", 32, 32)),
                null, Array.Empty<GroupMemberReadModel>(), TrustedEndpoint));
        var png = PngA;
        _blobStorage
            .Setup(b => b.DownloadBlobAsync(
                It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => DomainResult<BlobDownloadResult>.Success(
                new BlobDownloadResult(new MemoryStream(png), "image/png", png.Length)));

        await _cache.GetAvatarAsync(Channel, HintFor(SerializedRefA));
        serialized = SerializedRefB;
        png = PngB;
        var result = await _cache.GetAvatarAsync(Channel, HintFor(SerializedRefB));

        result.Should().Equal(PngB);
        _blobStorage.Verify(
            b => b.DownloadBlobAsync(It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Test]
    public async Task GetAvatarAsync_AvatarCleared_EvictsEntryAndReturnsNull()
    {
        var avatar = (GroupAvatarState)new GroupAvatarState.Custom(
            new EncryptedGroupAvatar(SerializedRefA, 5, "image/png", 32, 32));
        _profileQuery
            .Setup(q => q.GetGroupProfileAsync(Channel, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new GroupProfileReadModel(
                Channel, "Group", null, avatar, null, Array.Empty<GroupMemberReadModel>(), TrustedEndpoint));
        GivenDownload(PngA);

        await _cache.GetAvatarAsync(Channel, HintFor(SerializedRefA));

        // A matching hint is the fast path — the caller (ConversationStateService) only
        // consults the cache with the *current* read-model hash, which is null once the
        // avatar clears. A fresh hint forces the profile query that performs eviction.
        avatar = new GroupAvatarState.None();
        var cleared = await _cache.GetAvatarAsync(Channel, "new-hint-after-clear");
        cleared.Should().BeNull();

        // Eviction is proven by the follow-up fetch performing a real download again —
        // a lingering entry would hit its ref-hash match and skip the blob call.
        avatar = new GroupAvatarState.Custom(
            new EncryptedGroupAvatar(SerializedRefA, 5, "image/png", 32, 32));
        var restored = await _cache.GetAvatarAsync(Channel, HintFor(SerializedRefA));
        restored.Should().Equal(PngA);
        _blobStorage.Verify(
            b => b.DownloadBlobAsync(It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Test]
    public async Task GetAvatarAsync_NullHint_ResolvesProfileWithoutEvicting()
    {
        // Regression for the inspector delegation path: null is "no hint", never
        // an eviction signal — the call must still resolve and cache the avatar.
        GivenProfile(new GroupAvatarState.Custom(
            new EncryptedGroupAvatar(SerializedRefA, 5, "image/png", 32, 32)));
        GivenDownload(PngA);

        var result = await _cache.GetAvatarAsync(Channel, avatarHashHint: null);
        result.Should().Equal(PngA);

        var again = await _cache.GetAvatarAsync(Channel, avatarHashHint: null);
        again.Should().Equal(PngA);
        _blobStorage.Verify(
            b => b.DownloadBlobAsync(It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task GetAvatarAsync_UntrustedBlobEndpoint_FailsClosedWithoutDownload()
    {
        _serializer
            .Setup(s => s.Deserialize(It.IsAny<ReadOnlyMemory<byte>>()))
            .Returns(DomainResult<BlobReference>.Success(new BlobReference
            {
                Id = new BlobId("deadbeef"),
                CiphertextSha256 = new byte[32],
                EncryptionKey = new byte[32],
                BaseNonce = new byte[12],
                PlaintextSizeBytes = 5,
                CiphertextSizeBytes = 21,
                MimeType = "image/png",
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(1),
                StorageMode = BlobStorageMode.RelayHosted,
                RelayEndpointUri = "percolator://attacker.invalid:443",
            }));
        GivenProfile(new GroupAvatarState.Custom(
            new EncryptedGroupAvatar(SerializedRefA, 5, "image/png", 32, 32)));
        GivenDownload(PngA);

        var result = await _cache.GetAvatarAsync(Channel, HintFor(SerializedRefA));

        result.Should().BeNull("the blob endpoint is peer-supplied — only the channel's relay or a persona-linked relay may be dialed");
        _blobStorage.Verify(
            b => b.DownloadBlobAsync(It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task GetAvatarAsync_ProfileMissing_ReturnsNull()
    {
        _profileQuery
            .Setup(q => q.GetGroupProfileAsync(Channel, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GroupProfileReadModel?)null);

        var result = await _cache.GetAvatarAsync(Channel, "any-hint");

        result.Should().BeNull();
        _blobStorage.Verify(
            b => b.DownloadBlobAsync(It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
