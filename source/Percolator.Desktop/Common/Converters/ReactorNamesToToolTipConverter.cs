// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Converters;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Data.Converters;

/// <summary>
/// Formats a reaction chip's reactor-name list (<c>ReactionGroupModel.ReactorNames</c>)
/// as a tooltip string — e.g. <c>"You, Alice, Bob"</c>. Returns <c>null</c> (no tooltip) when
/// the list is absent or empty.
/// </summary>
public sealed class ReactorNamesToToolTipConverter : IValueConverter
{
    public static readonly ReactorNamesToToolTipConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value switch
        {
            IEnumerable<string> names => Join(names),
            string single when !string.IsNullOrWhiteSpace(single) => single,
            _ => null,
        };
    }

    private static string? Join(IEnumerable<string> names)
    {
        var joined = string.Join(", ", names.Where(n => !string.IsNullOrWhiteSpace(n)));
        return joined.Length == 0 ? null : joined;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
