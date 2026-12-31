// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace Percolator.Desktop.Common.Services;

/// <inheritdoc cref="IImageDownscalerService"/>
public sealed class ImageDownscalerService : IImageDownscalerService
{
    public Task<byte[]?> LoadDownscaledPngAsync(string path, CancellationToken ct = default) =>
        Task.Run(() => Downscale(path), ct);

    private static byte[]? Downscale(string path)
    {
        try
        {
            using var source = new Bitmap(path);
            var largest = Math.Max(source.PixelSize.Width, source.PixelSize.Height);
            var bitmap = source;
            Bitmap? scaled = null;
            if (largest > 256)
            {
                var ratio = 256.0 / largest;
                scaled = source.CreateScaledBitmap(
                    new Avalonia.PixelSize(
                        Math.Max(1, (int)(source.PixelSize.Width * ratio)),
                        Math.Max(1, (int)(source.PixelSize.Height * ratio))),
                    BitmapInterpolationMode.HighQuality);
                bitmap = scaled;
            }

            using (scaled)
            using (var ms = new MemoryStream())
            {
                bitmap.Save(ms, new PngBitmapEncoderOptions());
                var bytes = ms.ToArray();
                return bytes.Length <= Percolator.Domain.Identities.ValueObjects.AvatarPng.MaxBytes
                    ? bytes
                    : null;
            }
        }
        catch
        {
            return null;
        }
    }
}
