// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Converters;

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Percolator.Desktop.Common.Controls;
using Percolator.Desktop.Features.Chats.Models;

/// <summary>Maps <see cref="MessageDeliveryStatus"/> onto a receipt icon glyph.</summary>
public sealed class DeliveryStatusToGlyphConverter : IValueConverter
{
    public static readonly DeliveryStatusToGlyphConverter Instance = new();

    /// <summary>
    /// Read-receipt glyph: nf-md-check_decagram (U+F0791) — a filled badge containing a
    /// check, giving Read a silhouette distinct from Delivered's plain double-check
    /// (A4 fix: both used to map to <see cref="NerdGlyph.CheckAll"/>, differing only by
    /// brush). Kept as a raw codepoint rather than a <see cref="NerdGlyph"/> member so
    /// this change stays file-disjoint from the Wave-2 emoji-catalog work that also
    /// extends <see cref="NerdGlyph"/>; verify the codepoint against the bundled
    /// FiraCodeNerdFontMono cmap before promoting it into the enum.
    /// </summary>
    private const NerdGlyph ReadReceiptGlyph = (NerdGlyph)0xF0791;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            MessageDeliveryStatus.Sending => NerdGlyph.ClockOutline,
            MessageDeliveryStatus.Delivered => NerdGlyph.CheckAll,
            MessageDeliveryStatus.Read => ReadReceiptGlyph,
            MessageDeliveryStatus.Failed => NerdGlyph.AlertCircleOutline,
            _ => NerdGlyph.Check,
        };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Descriptive receipt tooltip per <see cref="MessageDeliveryStatus"/> —
/// "Sending…", "Sent", "Delivered", "Read", and "Failed — click to retry"
/// (the tick's Command is bound to <c>RetrySendCommand</c>).
/// </summary>
public sealed class DeliveryStatusToToolTipConverter : IValueConverter
{
    public static readonly DeliveryStatusToToolTipConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            MessageDeliveryStatus.Sending => "Sending…",
            MessageDeliveryStatus.Sent => "Sent",
            MessageDeliveryStatus.Delivered => "Delivered",
            MessageDeliveryStatus.Read => "Read",
            MessageDeliveryStatus.Failed => "Failed — click to retry",
            _ => "Sent",
        };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Maps <see cref="MessageDeliveryStatus"/> onto an on-accent receipt brush — the receipt
/// renders inside the outgoing bubble, whose background is the accent fill, so palette
/// keys must be the on-accent text set: Read is the primary (bright) tone, everything
/// pending is the dimmed secondary tone, Failed stays critical. Implements
/// <see cref="IMultiValueConverter"/> so views can add the ancestor
/// <c>TopLevel.ActualThemeVariant</c> as a second binding input — theme switches then
/// re-run the conversion instead of leaving the receipt on the stale palette.
/// </summary>
public sealed class DeliveryStatusToBrushConverter : IValueConverter, IMultiValueConverter
{
    public static readonly DeliveryStatusToBrushConverter Instance = new();

    private static readonly IBrush DimmedOnAccent = new ImmutableSolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        Convert(values.Count > 0 ? values[0] : null, targetType, parameter, culture);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            MessageDeliveryStatus.Read => "TextOnAccentFillColorPrimaryBrush",
            MessageDeliveryStatus.Failed => "SystemFillColorCriticalBrush",
            _ => "TextOnAccentFillColorSecondaryBrush",
        };

        if (Avalonia.Application.Current?.TryFindResource(
                key, Avalonia.Application.Current.ActualThemeVariant, out var res) == true
            && res is IBrush brush)
        {
            return brush;
        }

        return key switch
        {
            "TextOnAccentFillColorPrimaryBrush" => Avalonia.Media.Brushes.White,
            "SystemFillColorCriticalBrush" => Avalonia.Media.Brushes.Red,
            _ => DimmedOnAccent,
        };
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
