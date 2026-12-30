// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Converters;

using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

/// <summary>
/// Maps a boolean onto a <see cref="FontStyle"/> — <c>true</c> → <see cref="FontStyle.Italic"/>,
/// <c>false</c>/null → <see cref="FontStyle.Normal"/>. Fixes the A4 bug where a bool→bool
/// converter (<c>StringConverters.IsNullOrEmpty</c>) fed <c>FontStyle</c> directly, so
/// tombstoned message text never rendered italic. Pass <c>"Invert"</c> as the converter
/// parameter to flip the mapping.
/// </summary>
public sealed class BoolToFontStyleConverter : IValueConverter
{
    public static readonly BoolToFontStyleConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is true;
        if (parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase))
        {
            flag = !flag;
        }

        return flag ? FontStyle.Italic : FontStyle.Normal;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
