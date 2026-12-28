using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Styling;
using Percolator.Desktop.Features.Transports.Models;

namespace Percolator.Desktop.Common.Converters;

/// <summary>
/// Maps <see cref="RelayConnectionStatus"/> to the health-dot brush (green/amber/red/grey).
/// Brushes resolve through the application theme dictionaries at convert time so the dot
/// tracks light/dark/high-contrast switches ([UIR-02]).
/// </summary>
public sealed class RelayStatusToBrushConverter : IValueConverter
{
    public static readonly RelayStatusToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            RelayConnectionStatus.Connected => "SystemFillColorSuccessBrush",
            RelayConnectionStatus.Connecting or RelayConnectionStatus.Reconnecting => "SystemFillColorCautionBrush",
            RelayConnectionStatus.Failed => "SystemFillColorCriticalBrush",
            _ => "TextFillColorDisabledBrush",
        };

        if (Avalonia.Application.Current?.TryFindResource(
                key, Avalonia.Application.Current.ActualThemeVariant, out var res) == true
            && res is IBrush brush)
        {
            return brush;
        }

        // Last-resort fallbacks (e.g. unit tests with no Application): static palette values.
        return key switch
        {
            "SystemFillColorSuccessBrush" => Brushes.Green,
            "SystemFillColorCautionBrush" => Brushes.Orange,
            "SystemFillColorCriticalBrush" => Brushes.Red,
            _ => Brushes.Gray,
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
