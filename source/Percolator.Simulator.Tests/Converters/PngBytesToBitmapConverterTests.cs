namespace Percolator.Simulator.Tests.Converters;

using System;
using System.Globalization;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Simulator.Converters;

[TestFixture]
public sealed class PngBytesToBitmapConverterTests
{
    private readonly PngBytesToBitmapConverter _converter = PngBytesToBitmapConverter.Instance;

    [Test]
    public void Convert_NullOrEmpty_ReturnsNull()
    {
        _converter.Convert(null, typeof(object), null, CultureInfo.InvariantCulture).Should().BeNull();
        _converter.Convert(Array.Empty<byte>(), typeof(object), null, CultureInfo.InvariantCulture).Should().BeNull();
        _converter.Convert("not bytes", typeof(object), null, CultureInfo.InvariantCulture).Should().BeNull();
    }

    [Test]
    public void Convert_InvalidImageBytes_ReturnsNullWithoutThrowing()
    {
        var invalidBytes = new byte[] { 0x01, 0x02, 0x03, 0x04 };
        var result = _converter.Convert(invalidBytes, typeof(object), null, CultureInfo.InvariantCulture);
        result.Should().BeNull();
    }

    [Test]
    public void ConvertBack_ThrowsNotSupportedException()
    {
        var action = () => _converter.ConvertBack(null, typeof(object), null, CultureInfo.InvariantCulture);
        action.Should().Throw<NotSupportedException>();
    }
}
