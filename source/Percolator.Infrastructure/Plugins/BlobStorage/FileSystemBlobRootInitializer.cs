namespace Percolator.Infrastructure.Plugins.BlobStorage;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Hosting;
using Percolator.Domain.Common;

/// <summary>
/// <see cref="IBlobRootInitializer"/> over the local filesystem: ensures the
/// blind-blob root exists and sweeps orphaned <c>*.percolator-part</c> staging
/// files left behind by interrupted transfers. Legitimate <c>.blob</c> payloads
/// and every other file are left untouched. The root directory is
/// constructor-injected at composition — the same pattern
/// <see cref="LocalFileChunkStore"/> uses — so the shared port never sees
/// host-local path types.
/// </summary>
public sealed class FileSystemBlobRootInitializer : IBlobRootInitializer
{
    private const string StagingFilePattern = "*.percolator-part";

    private readonly string _rootDirectory;

    public FileSystemBlobRootInitializer(string? rootDirectory = null)
    {
        _rootDirectory = rootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Percolator",
            "Blobs");
    }

    public Task<DomainResult> InitializeAsync(CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled<DomainResult>(ct);
        }

        try
        {
            Directory.CreateDirectory(_rootDirectory);

            foreach (var orphan in Directory.EnumerateFiles(_rootDirectory, StagingFilePattern))
            {
                ct.ThrowIfCancellationRequested();
                File.Delete(orphan);
            }

            return Task.FromResult(DomainResult.Success());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(DomainResult.Failure(new DomainError(
                RelayLifecycleErrorCodes.StartupFailed,
                $"Blob root '{_rootDirectory}' could not be initialized: {ex.Message}")));
        }
    }
}
