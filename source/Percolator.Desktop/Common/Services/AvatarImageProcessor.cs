using Avalonia.Media.Imaging;

namespace Percolator.Desktop.Common.Services;

/// <inheritdoc cref="IAvatarImageProcessor"/>
public sealed class AvatarImageProcessor : IAvatarImageProcessor
{
    public Task<byte[]?> LoadDownscaledPngBytesAsync(string path, int maxDimension, CancellationToken ct) =>
        Task.Run(() => Load(path, maxDimension), ct);

    private static byte[]? Load(string path, int maxDimension)
    {
        try
        {
            using var source = new Bitmap(path);
            var largest = Math.Max(source.PixelSize.Width, source.PixelSize.Height);
            var bitmap = source;
            Bitmap? scaled = null;
            if (largest > maxDimension)
            {
                var ratio = (double)maxDimension / largest;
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
                bitmap.Save(ms);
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
