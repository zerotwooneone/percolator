namespace Percolator.Infrastructure.Plugins.BlobStorage;

using System;

/// <summary>
/// Filesystem directory where inbound blob uploads are staged before commit.
/// Compositions point this at the blob root itself so staged
/// <c>.percolator-part</c> residue lands on the same filesystem as the chunk
/// store (and inside the host's designated writable mount) and is swept by
/// <see cref="FileSystemBlobRootInitializer"/> on the next boot.
/// </summary>
public sealed class BlobStagingOptions
{
    public string StagingDirectory { get; }

    public BlobStagingOptions(string stagingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);
        StagingDirectory = stagingDirectory;
    }
}
