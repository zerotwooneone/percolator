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
using Percolator.PluginSdk;

namespace Percolator.Desktop.Tests.Common.Services;

[TestFixture]
public sealed class GroupAvatarCacheTests
{
    private static readonly ChannelId Channel = ChannelId.New();
    private static readonly byte[] SerializedRefA = SHA256.HashData(new byte[] { 0xA1 });
    private static readonly byte[] SerializedRefB = SHA256.HashData(new byte[] { 0xB2 });
    private static readonly byte[] PngA = { 0x89, 0x50, 0x4E, 0x47, 0x01 };
    private static readonly byte[] PngB = { 0x89, 0x50, 0x4E, 0x47, 0x02 };

    private Mock<IGroupProfileQueryService> _profileQuery = null!;
    private Mock<IGroupAvatarReferenceSerializer> _serializer = null!;
    private Mock<IBlobStorageService> _blobStorage = null!;
    private GroupAvatarCache _cache = null!;

    [SetUp]
    public void SetUp()
    {
        _profileQuery = new Mock<IGroupProfileQueryService>();
        _serializer = new Mock<IGroupAvatarReferenceSerializer>();
        _blobStorage = new Mock<IBlobStorageService>();

        var provider = new ServiceCollection()
            .AddSingleton(_profileQuery.Object)
            .AddSingleton(_serializer.Object)
            .AddSingleton(_blobStorage.Object)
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
            }));
    }

    [TearDown]
    public void TearDown() => _cache.Dispose();

    private void GivenProfile(GroupAvatarState avatar)
    {
        _profileQuery
            .Setup(q => q.GetGroupProfileAsync(Channel, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroupProfileReadModel(
                Channel, "Group", null, avatar, null, Array.Empty<GroupMemberReadModel>()));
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

    [Test]
    public async Task GetAvatarAsync_SameReference_RevalidatesProfileButSkipsRedownload()
    {
        // Every call resolves the profile so a changed reference can never be shadowed
        // by a stale entry — only the blob download is skipped on a ref-hash match.
        GivenProfile(new GroupAvatarState.Custom(
            new EncryptedGroupAvatar(SerializedRefA, 5, "image/png", 32, 32)));
        GivenDownload(PngA);

        var first = await _cache.GetAvatarAsync(Channel);
        var second = await _cache.GetAvatarAsync(Channel);

        first.Should().Equal(PngA);
        second.Should().Equal(PngA);
        _profileQuery.Verify(
            q => q.GetGroupProfileAsync(It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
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
                null, Array.Empty<GroupMemberReadModel>()));
        var png = PngA;
        _blobStorage
            .Setup(b => b.DownloadBlobAsync(
                It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => DomainResult<BlobDownloadResult>.Success(
                new BlobDownloadResult(new MemoryStream(png), "image/png", png.Length)));

        await _cache.GetAvatarAsync(Channel);
        serialized = SerializedRefB;
        png = PngB;
        var result = await _cache.GetAvatarAsync(Channel);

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
                Channel, "Group", null, avatar, null, Array.Empty<GroupMemberReadModel>()));
        GivenDownload(PngA);

        await _cache.GetAvatarAsync(Channel);

        avatar = new GroupAvatarState.None();
        var cleared = await _cache.GetAvatarAsync(Channel);
        cleared.Should().BeNull();

        // Eviction is proven by the follow-up fetch performing a real download again —
        // a lingering entry would hit its ref-hash match and skip the blob call.
        avatar = new GroupAvatarState.Custom(
            new EncryptedGroupAvatar(SerializedRefA, 5, "image/png", 32, 32));
        var restored = await _cache.GetAvatarAsync(Channel);
        restored.Should().Equal(PngA);
        _blobStorage.Verify(
            b => b.DownloadBlobAsync(It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Test]
    public async Task GetAvatarAsync_ProfileMissing_ReturnsNull()
    {
        _profileQuery
            .Setup(q => q.GetGroupProfileAsync(Channel, It.IsAny<CancellationToken>()))
            .ReturnsAsync((GroupProfileReadModel?)null);

        var result = await _cache.GetAvatarAsync(Channel);

        result.Should().BeNull();
        _blobStorage.Verify(
            b => b.DownloadBlobAsync(It.IsAny<BlobDownloadRequest>(), null, It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
