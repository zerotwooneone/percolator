namespace Percolator.Desktop.Tests.Common.Converters;

using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Converters;
using Percolator.Desktop.Common.Controls;
using Percolator.Desktop.Features.Chats.Models;

[TestFixture]
public sealed class DeliveryStatusConvertersTests
{
    // Read-receipt glyph lives in DeliveryStatusToGlyphConverter as a private const
    // (nf-md-check_decagram, U+F0791) pending promotion into NerdGlyph — mirrored here.
    private const NerdGlyph ReadReceiptGlyph = (NerdGlyph)0xF0791;

    [TestCase(MessageDeliveryStatus.Sending, NerdGlyph.ClockOutline)]
    [TestCase(MessageDeliveryStatus.Sent, NerdGlyph.Check)]
    [TestCase(MessageDeliveryStatus.Delivered, NerdGlyph.CheckAll)]
    [TestCase(MessageDeliveryStatus.Read, ReadReceiptGlyph)]
    [TestCase(MessageDeliveryStatus.Failed, NerdGlyph.AlertCircleOutline)]
    public void GlyphConverter_MapsEveryStatus(MessageDeliveryStatus status, NerdGlyph expected)
    {
        DeliveryStatusToGlyphConverter.Instance
            .Convert(status, typeof(NerdGlyph), null, CultureInfo.InvariantCulture)
            .Should().Be(expected);
    }

    [Test]
    public void GlyphConverter_UnknownOrNull_FallsBackToCheck()
    {
        var converter = DeliveryStatusToGlyphConverter.Instance;
        converter.Convert(null, typeof(NerdGlyph), null, CultureInfo.InvariantCulture)
            .Should().Be(NerdGlyph.Check);
        converter.Convert((MessageDeliveryStatus)999, typeof(NerdGlyph), null, CultureInfo.InvariantCulture)
            .Should().Be(NerdGlyph.Check);
    }

    [Test]
    public void GlyphConverter_Read_IsDistinctFromDelivered()
    {
        var converter = DeliveryStatusToGlyphConverter.Instance;
        var read = converter.Convert(MessageDeliveryStatus.Read, typeof(NerdGlyph), null, CultureInfo.InvariantCulture);
        var delivered = converter.Convert(MessageDeliveryStatus.Delivered, typeof(NerdGlyph), null, CultureInfo.InvariantCulture);

        read.Should().NotBe(delivered,
            "A4: Delivered and Read must not share a glyph — the brush difference alone was invisible");
    }

    [TestCase(MessageDeliveryStatus.Sending, "Sending…")]
    [TestCase(MessageDeliveryStatus.Sent, "Sent")]
    [TestCase(MessageDeliveryStatus.Delivered, "Delivered")]
    [TestCase(MessageDeliveryStatus.Read, "Read")]
    [TestCase(MessageDeliveryStatus.Failed, "Failed — click to retry")]
    public void ToolTipConverter_MapsEveryStatus(MessageDeliveryStatus status, string expected)
    {
        DeliveryStatusToToolTipConverter.Instance
            .Convert(status, typeof(string), null, CultureInfo.InvariantCulture)
            .Should().Be(expected);
    }

    // Shared per-assembly session (single dispatcher thread) — see HeadlessTestAppBuilder.
    // DeliveryStatusToBrushConverter.Convert reads Application.Current.ActualThemeVariant
    // and TryFindResource — the Application is bound to the session's UI thread, so these
    // must run inside a dispatch or VerifyAccess throws.
    private static HeadlessUnitTestSession Session => HeadlessUnitTestSession
        .GetOrStartForAssembly(typeof(HeadlessTestAppBuilder).Assembly);

    [Test]
    public async Task BrushConverter_ReturnsBrushForEveryStatus()
    {
        await Session.Dispatch(() =>
        {
            var converter = DeliveryStatusToBrushConverter.Instance;
            foreach (MessageDeliveryStatus status in Enum.GetValues<MessageDeliveryStatus>())
            {
                converter.Convert(status, typeof(IBrush), null, CultureInfo.InvariantCulture)
                    .Should().BeAssignableTo<IBrush>($"status {status} must resolve to a brush");
            }
        }, CancellationToken.None);
    }

    [Test]
    public async Task BrushConverter_Read_DiffersFromDelivered()
    {
        await Session.Dispatch(() =>
        {
            // ActualThemeVariant is shared mutable state mutated by other fixtures
            // (AvaloniaThemeServiceTests sets HighContrast, where the TextOnAccent palette
            // legitimately collapses to flat black) — pin Dark, the app's default theme,
            // so the distinctness contract is checked deterministically.
            var app = Avalonia.Application.Current!;
            var previous = app.RequestedThemeVariant;
            try
            {
                app.RequestedThemeVariant = ThemeVariant.Dark;

                var converter = DeliveryStatusToBrushConverter.Instance;
                var read = converter.Convert(MessageDeliveryStatus.Read, typeof(IBrush), null, CultureInfo.InvariantCulture)
                    .Should().BeAssignableTo<ISolidColorBrush>().Subject;
                var delivered = converter.Convert(MessageDeliveryStatus.Delivered, typeof(IBrush), null, CultureInfo.InvariantCulture)
                    .Should().BeAssignableTo<ISolidColorBrush>().Subject;

                (read.Color, read.Opacity).Should().NotBe((delivered.Color, delivered.Opacity),
                    "Read and Delivered receipts must be visually distinct on the accent bubble");
            }
            finally
            {
                app.RequestedThemeVariant = previous;
            }
        }, CancellationToken.None);
    }

    [Test]
    public async Task BrushConverter_MultiBinding_UsesStatusInput()
    {
        await Session.Dispatch(() =>
        {
            var converter = (IMultiValueConverter)DeliveryStatusToBrushConverter.Instance;
            var viaMulti = converter.Convert(
                new object?[] { MessageDeliveryStatus.Read, ThemeVariant.Dark },
                typeof(IBrush), null, CultureInfo.InvariantCulture);
            var viaSingle = DeliveryStatusToBrushConverter.Instance
                .Convert(MessageDeliveryStatus.Read, typeof(IBrush), null, CultureInfo.InvariantCulture);

            viaMulti.Should().BeAssignableTo<IBrush>().And.BeSameAs(viaSingle,
                "the multi-value path must resolve from the status input (values[0]) and ignore the theme trigger");
        }, CancellationToken.None);
    }

    [Test]
    public void ContinuationMarginConverter_True_TightensTopMargin()
    {
        var converter = ContinuationMarginConverter.Instance;
        var cont = (Thickness)converter.Convert(true, typeof(Thickness), null, CultureInfo.InvariantCulture)!;
        var grouped = (Thickness)converter.Convert(false, typeof(Thickness), null, CultureInfo.InvariantCulture)!;

        cont.Top.Should().BeLessThan(grouped.Top);
        grouped.Top.Should().Be(4);
        cont.Top.Should().Be(1);
    }
}
