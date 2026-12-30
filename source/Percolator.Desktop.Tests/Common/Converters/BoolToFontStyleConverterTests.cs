namespace Percolator.Desktop.Tests.Common.Converters;

using System.Globalization;
using Avalonia.Media;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Converters;

[TestFixture]
public sealed class BoolToFontStyleConverterTests
{
    [Test]
    public void Convert_True_ReturnsItalic()
    {
        BoolToFontStyleConverter.Instance
            .Convert(true, typeof(FontStyle), null, CultureInfo.InvariantCulture)
            .Should().Be(FontStyle.Italic);
    }

    [Test]
    public void Convert_False_ReturnsNormal()
    {
        BoolToFontStyleConverter.Instance
            .Convert(false, typeof(FontStyle), null, CultureInfo.InvariantCulture)
            .Should().Be(FontStyle.Normal);
    }

    [Test]
    public void Convert_NullOrNonBool_ReturnsNormal()
    {
        var converter = BoolToFontStyleConverter.Instance;
        converter.Convert(null, typeof(FontStyle), null, CultureInfo.InvariantCulture)
            .Should().Be(FontStyle.Normal);
        converter.Convert("not a bool", typeof(FontStyle), null, CultureInfo.InvariantCulture)
            .Should().Be(FontStyle.Normal);
    }

    [Test]
    public void Convert_InvertParameter_FlipsMapping()
    {
        var converter = BoolToFontStyleConverter.Instance;
        converter.Convert(true, typeof(FontStyle), "Invert", CultureInfo.InvariantCulture)
            .Should().Be(FontStyle.Normal);
        converter.Convert(false, typeof(FontStyle), "Invert", CultureInfo.InvariantCulture)
            .Should().Be(FontStyle.Italic);
    }
}
