namespace Percolator.ApplicationIntegrationTests.Infrastructure;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Percolator.Application.Hosting;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.PluginSdk;

/// <summary>
/// §4.2 blob-hygiene coverage: <see cref="FileSystemBlobRootInitializer"/> sweeps
/// orphaned <c>.percolator-part</c> staging files out of a real blob root while
/// committed <c>.blob</c> payloads survive — same residue cleanup the relay host
/// and Desktop run at startup.
/// </summary>
[TestFixture]
public sealed class BlobRootInitializerIntegrationTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "percolator-blobroot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    [Test]
    public async Task InitializeAsync_SweepsOrphanedPartFiles_AndPreservesCommittedBlobs()
    {
        // Arrange: a committed blob written through the real chunk store, plus an
        // orphaned staging file and an unrelated file in the same root.
        var payload = Encoding.UTF8.GetBytes("committed blob payload");
        var blobId = BlobId.FromSha256(SHA256.HashData(payload));
        var store = new LocalFileChunkStore(_root);
        await store.SaveBlobAsync(blobId, new MemoryStream(payload)).ConfigureAwait(false);
        (await store.HasBlobAsync(blobId).ConfigureAwait(false)).Should().BeTrue();

        var orphanPart = Path.Combine(_root, $"{blobId.HexDigest}_{Guid.NewGuid():N}.percolator-part");
        var secondOrphan = Path.Combine(_root, $"stale_{Guid.NewGuid():N}.percolator-part");
        var unrelated = Path.Combine(_root, "operator-note.txt");
        await File.WriteAllTextAsync(orphanPart, "truncated staging residue").ConfigureAwait(false);
        await File.WriteAllTextAsync(secondOrphan, "interrupted upload").ConfigureAwait(false);
        await File.WriteAllTextAsync(unrelated, "not a staging file").ConfigureAwait(false);

        // Act: the real shared initializer sweeps the root.
        IBlobRootInitializer initializer = new FileSystemBlobRootInitializer(_root);
        var result = await initializer.InitializeAsync().ConfigureAwait(false);

        // Assert: orphans gone, committed blob + unrelated file intact.
        result.IsSuccess.Should().BeTrue();
        File.Exists(orphanPart).Should().BeFalse("orphaned .percolator-part residue must be swept");
        File.Exists(secondOrphan).Should().BeFalse("orphaned .percolator-part residue must be swept");
        Directory.GetFiles(_root, "*.percolator-part").Should().BeEmpty();
        (await store.HasBlobAsync(blobId).ConfigureAwait(false)).Should().BeTrue("committed .blob payloads must survive the sweep");
        File.Exists(unrelated).Should().BeTrue();
    }

    [Test]
    public async Task InitializeAsync_OnMissingRoot_CreatesIt_AndSucceeds()
    {
        var missing = Path.Combine(_root, "not-yet-created");
        IBlobRootInitializer initializer = new FileSystemBlobRootInitializer(missing);

        var result = await initializer.InitializeAsync().ConfigureAwait(false);

        result.IsSuccess.Should().BeTrue();
        Directory.Exists(missing).Should().BeTrue();
    }
}
