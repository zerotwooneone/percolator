namespace Percolator.Desktop.Tests.Common.Converters;

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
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

    [Test]
    public void BrushConverter_ReturnsBrushForEveryStatus()
    {
        var converter = DeliveryStatusToBrushConverter.Instance;
        foreach (MessageDeliveryStatus status in Enum.GetValues<MessageDeliveryStatus>())
        {
            converter.Convert(status, typeof(IBrush), null, CultureInfo.InvariantCulture)
                .Should().BeAssignableTo<IBrush>($"status {status} must resolve to a brush");
        }
    }

    [Test]
    public void BrushConverter_Read_DiffersFromDelivered()
    {
        var converter = DeliveryStatusToBrushConverter.Instance;
        var read = converter.Convert(MessageDeliveryStatus.Read, typeof(IBrush), null, CultureInfo.InvariantCulture)
            .Should().BeAssignableTo<ISolidColorBrush>().Subject;
        var delivered = converter.Convert(MessageDeliveryStatus.Delivered, typeof(IBrush), null, CultureInfo.InvariantCulture)
            .Should().BeAssignableTo<ISolidColorBrush>().Subject;

        (read.Color, read.Opacity).Should().NotBe((delivered.Color, delivered.Opacity),
            "Read and Delivered receipts must be visually distinct on the accent bubble");
    }

    [Test]
    public void BrushConverter_MultiBinding_UsesStatusInput()
    {
        var converter = (IMultiValueConverter)DeliveryStatusToBrushConverter.Instance;
        var viaMulti = converter.Convert(
            new object?[] { MessageDeliveryStatus.Read, ThemeVariant.Dark },
            typeof(IBrush), null, CultureInfo.InvariantCulture);
        var viaSingle = DeliveryStatusToBrushConverter.Instance
            .Convert(MessageDeliveryStatus.Read, typeof(IBrush), null, CultureInfo.InvariantCulture);

        viaMulti.Should().BeAssignableTo<IBrush>().And.BeSameAs(viaSingle,
            "the multi-value path must resolve from the status input (values[0]) and ignore the theme trigger");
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
