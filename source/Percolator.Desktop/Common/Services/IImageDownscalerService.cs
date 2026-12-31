// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using System.Threading;
using System.Threading.Tasks;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Loads an image file and produces an avatar-safe PNG (≤256px, ≤512 KiB) off the UI
/// thread — the single home for image decoding so ViewModels never touch
/// <c>Avalonia.Media.Imaging.Bitmap</c> ([VM-002]).
/// </summary>
public interface IImageDownscalerService
{
    /// <summary>
    /// Returns the downscaled PNG bytes, or <c>null</c> when the file is not a loadable
    /// image or the result still exceeds the avatar byte cap.
    /// </summary>
    Task<byte[]?> LoadDownscaledPngAsync(string path, CancellationToken ct = default);
}
