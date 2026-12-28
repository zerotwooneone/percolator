// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Converters;

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Percolator.Desktop.Common.Controls;
using Percolator.Desktop.Features.Chats.Models;

/// <summary>Maps <see cref="MessageDeliveryStatus"/> onto a receipt icon glyph.</summary>
public sealed class DeliveryStatusToGlyphConverter : IValueConverter
{
    public static readonly DeliveryStatusToGlyphConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            MessageDeliveryStatus.Sending => NerdGlyph.ClockOutline,
            MessageDeliveryStatus.Delivered => NerdGlyph.CheckAll,
            MessageDeliveryStatus.Read => NerdGlyph.CheckAll,
            MessageDeliveryStatus.Failed => NerdGlyph.AlertCircleOutline,
            _ => NerdGlyph.Check,
        };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Maps <see cref="MessageDeliveryStatus"/> onto a theme brush.</summary>
public sealed class DeliveryStatusToBrushConverter : IValueConverter
{
    public static readonly DeliveryStatusToBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            MessageDeliveryStatus.Read => "AccentFillColorDefaultBrush",
            MessageDeliveryStatus.Failed => "SystemFillColorCriticalBrush",
            _ => "TextFillColorSecondaryBrush",
        };

        if (Avalonia.Application.Current?.TryFindResource(
                key, Avalonia.Application.Current.ActualThemeVariant, out var res) == true
            && res is IBrush brush)
        {
            return brush;
        }

        return Avalonia.Media.Brushes.Gray;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Tightens a grouped-message row's top margin when it continues the previous sender.</summary>
public sealed class ContinuationMarginConverter : IValueConverter
{
    public static readonly ContinuationMarginConverter Instance = new();

    private static readonly Thickness Grouped = new(0, 4, 0, 0);
    private static readonly Thickness Continuation = new(0, 1, 0, 0);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Continuation : Grouped;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
