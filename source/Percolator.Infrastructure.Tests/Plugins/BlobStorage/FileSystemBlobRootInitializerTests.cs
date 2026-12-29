namespace Percolator.Infrastructure.Tests.Plugins.BlobStorage;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Hosting;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.PluginSdk;

[TestFixture]
public sealed class FileSystemBlobRootInitializerTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "perc-blob-init-test-" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        }
        else if (File.Exists(_root))
        {
            try { File.Delete(_root); } catch { /* best effort */ }
        }
    }

    [Test]
    public async Task InitializeAsync_CreatesMissingRootDirectory()
    {
        var initializer = new FileSystemBlobRootInitializer(_root);
        Directory.Exists(_root).Should().BeFalse();

        var result = await initializer.InitializeAsync();

        result.IsSuccess.Should().BeTrue();
        Directory.Exists(_root).Should().BeTrue();
    }

    [Test]
    public async Task InitializeAsync_SweepsPartOrphans_LeavesBlobAndOtherFiles()
    {
        Directory.CreateDirectory(_root);
        var orphanA = Path.Combine(_root, "abc123.percolator-part");
        var orphanB = Path.Combine(_root, "def456.percolator-part");
        var payload = Path.Combine(_root, "feedface.blob");
        var unrelated = Path.Combine(_root, "notes.txt");
        await File.WriteAllTextAsync(orphanA, "partial-a");
        await File.WriteAllTextAsync(orphanB, "partial-b");
        await File.WriteAllTextAsync(payload, "blob-payload");
        await File.WriteAllTextAsync(unrelated, "not ours");

        var initializer = new FileSystemBlobRootInitializer(_root);
        var result = await initializer.InitializeAsync();

        result.IsSuccess.Should().BeTrue();
        File.Exists(orphanA).Should().BeFalse();
        File.Exists(orphanB).Should().BeFalse();
        File.Exists(payload).Should().BeTrue();
        File.Exists(unrelated).Should().BeTrue();
        (await File.ReadAllTextAsync(payload)).Should().Be("blob-payload");
    }

    [Test]
    public async Task InitializeAsync_PreservesBlobCommittedThroughRealChunkStore()
    {
        // A committed blob written through the real chunk store (sha256-named
        // .blob file) alongside orphaned staging residue.
        Directory.CreateDirectory(_root);
        var payload = Encoding.UTF8.GetBytes("committed blob payload");
        var blobId = BlobId.FromSha256(SHA256.HashData(payload));
        var store = new LocalFileChunkStore(_root);
        await store.SaveBlobAsync(blobId, new MemoryStream(payload)).ConfigureAwait(false);

        var orphanPart = Path.Combine(_root, $"{blobId.HexDigest}_{Guid.NewGuid():N}.percolator-part");
        await File.WriteAllTextAsync(orphanPart, "truncated staging residue").ConfigureAwait(false);

        var initializer = new FileSystemBlobRootInitializer(_root);
        var result = await initializer.InitializeAsync();

        result.IsSuccess.Should().BeTrue();
        File.Exists(orphanPart).Should().BeFalse("orphaned .percolator-part residue must be swept");
        Directory.GetFiles(_root, "*.percolator-part").Should().BeEmpty();
        (await store.HasBlobAsync(blobId).ConfigureAwait(false)).Should().BeTrue("committed .blob payloads must survive the sweep");
    }

    [Test]
    public async Task InitializeAsync_RootOccupiedByRegularFile_ReturnsStartupFailed()
    {
        await File.WriteAllTextAsync(_root, "a file, not a directory");

        var initializer = new FileSystemBlobRootInitializer(_root);
        var result = await initializer.InitializeAsync();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayLifecycleErrorCodes.StartupFailed);
    }
}
