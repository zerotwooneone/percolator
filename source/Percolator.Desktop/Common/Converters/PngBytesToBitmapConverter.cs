// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/Converter.spec.md before modifying this file.

using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace Percolator.Desktop.Common.Converters;

/// <summary>
/// Decodes PNG bytes into an <see cref="Bitmap"/> once per array reference
/// ([UISS-002] — byte[] is the UI-agnostic cache shape; decoding is a view concern).
/// </summary>
public sealed class PngBytesToBitmapConverter : IValueConverter
{
    public static readonly PngBytesToBitmapConverter Instance = new();

    private static readonly ConditionalWeakTable<byte[], Bitmap> Cache = new();

    private PngBytesToBitmapConverter() { }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not byte[] { Length: > 0 } bytes)
        {
            return null;
        }

        if (Cache.TryGetValue(bytes, out var cached))
        {
            return cached;
        }

        try
        {
            var bitmap = new Bitmap(new MemoryStream(bytes, writable: false));
            Cache.AddOrUpdate(bytes, bitmap);
            return bitmap;
        }
        catch (Exception ex)
        {
            // Corrupt/non-PNG bytes fall back to identicon rendering (null return) —
            // surfaced via the Avalonia log sink rather than swallowed silently.
            Avalonia.Logging.Logger
                .TryGet(Avalonia.Logging.LogEventLevel.Warning, "Percolator.Converters")
                ?.Log(this, "PNG bitmap decode failed: {ExceptionType}: {Message}", ex.GetType().Name, ex.Message);
            return null;
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
