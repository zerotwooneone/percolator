namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Decodes a picked image file and produces a bounded PNG for avatar storage —
/// the Avalonia <c>Bitmap</c> seam that keeps ViewModels free of
/// <c>Avalonia.Media.Imaging</c> ([VM-002]).
/// </summary>
public interface IAvatarImageProcessor
{
    /// <summary>
    /// Loads <paramref name="path"/>, downscales so the largest dimension is at most
    /// <paramref name="maxDimension"/> pixels, and re-encodes as PNG. Returns
    /// <c>null</c> when the file cannot be decoded or the encoded PNG exceeds
    /// <see cref="Percolator.Domain.Identities.ValueObjects.AvatarPng.MaxBytes"/>.
    /// </summary>
    Task<byte[]?> LoadDownscaledPngBytesAsync(string path, int maxDimension, CancellationToken ct);
}
