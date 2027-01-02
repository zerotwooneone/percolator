// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Percolator.Apps.FileTransfer.Features.TransferNegotiation;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Abstraction over OS shell launches (open data folder, view logs) so ViewModels
/// never invoke platform process APIs directly.
/// </summary>
public interface ILauncherService
{
    /// <summary>Opens a filesystem directory in the OS file manager. Returns false on failure.</summary>
    Task<bool> OpenDirectoryAsync(string path, CancellationToken ct = default);

    /// <summary>
    /// Highlights a file or directory in the OS file manager (<c>explorer /select</c> on Windows).
    /// Returns false when the path is invalid, unsafe, or no longer exists on disk.
    /// </summary>
    Task<bool> RevealInFileManagerAsync(RootDirectoryPath directory, CancellationToken ct = default);
}
