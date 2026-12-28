namespace Percolator.Desktop.Tests.Common.Converters;

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Converters;
using Percolator.Desktop.Common.Controls;
using Percolator.Desktop.Features.Chats.Models;

[TestFixture]
public sealed class DeliveryStatusConvertersTests
{
    [TestCase(MessageDeliveryStatus.Sending, NerdGlyph.ClockOutline)]
    [TestCase(MessageDeliveryStatus.Sent, NerdGlyph.Check)]
    [TestCase(MessageDeliveryStatus.Delivered, NerdGlyph.CheckAll)]
    [TestCase(MessageDeliveryStatus.Read, NerdGlyph.CheckAll)]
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
