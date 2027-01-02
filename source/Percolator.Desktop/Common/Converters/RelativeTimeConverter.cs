// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Converters;

using System;
using System.Globalization;
using Avalonia.Data.Converters;

/// <summary>
/// Buckets a timestamp into compact sidebar text: same day → short time
/// (<c>"t"</c>, e.g. <c>2:39 PM</c>), same year → <c>"MMM d"</c> (e.g.
/// <c>Jan 1</c>), older → <c>"MMM d, yyyy"</c>. Used by the conversation-row
/// last-activity timestamp. The pure <see cref="Format"/> helper keeps the
/// ambient clock out of <see cref="Convert"/> so tests pin <c>now</c> and
/// <see cref="CultureInfo"/> deterministically.
/// </summary>
public sealed class RelativeTimeConverter : IValueConverter
{
    public static readonly RelativeTimeConverter Instance = new();

    internal static string Format(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var local = timestamp.ToLocalTime();
        var today = now.ToLocalTime().Date;

        if (local.Date == today)
        {
            return local.ToString("t", CultureInfo.CurrentCulture);
        }

        return local.Year == today.Year
            ? local.ToString("MMM d", CultureInfo.CurrentCulture)
            : local.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is DateTimeOffset dto
            ? Format(dto, DateTimeOffset.Now)
            : string.Empty;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
