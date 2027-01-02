namespace Percolator.Desktop.Tests.Common.Converters;

using System.Globalization;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Converters;

[TestFixture]
public sealed class RelativeTimeConverterTests
{
    private CultureInfo _previousCulture;

    [SetUp]
    public void PinCulture()
    {
        _previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    }

    [TearDown]
    public void RestoreCulture() => CultureInfo.CurrentCulture = _previousCulture;

    [Test]
    public void Format_SameDay_RendersShortTime()
    {
        var now = new DateTimeOffset(2025, 6, 15, 18, 0, 0, TimeSpan.Zero);
        var stamp = new DateTimeOffset(2025, 6, 15, 14, 39, 0, TimeSpan.Zero);

        RelativeTimeConverter.Format(stamp, now)
            .Should().Be(stamp.ToLocalTime().ToString("t", CultureInfo.InvariantCulture));
    }

    [Test]
    public void Format_SameYearDifferentDay_RendersMonthDay()
    {
        var now = new DateTimeOffset(2025, 6, 15, 18, 0, 0, TimeSpan.Zero);
        var stamp = new DateTimeOffset(2025, 1, 1, 9, 0, 0, TimeSpan.Zero);

        RelativeTimeConverter.Format(stamp, now)
            .Should().Be("Jan 1");
    }

    [Test]
    public void Format_PriorYear_RendersMonthDayYear()
    {
        var now = new DateTimeOffset(2025, 6, 15, 18, 0, 0, TimeSpan.Zero);
        var stamp = new DateTimeOffset(2024, 1, 1, 9, 0, 0, TimeSpan.Zero);

        RelativeTimeConverter.Format(stamp, now)
            .Should().Be("Jan 1, 2024");
    }

    [Test]
    public void Convert_NonTimestamp_ReturnsEmpty()
    {
        RelativeTimeConverter.Instance
            .Convert("not a date", typeof(string), null, CultureInfo.InvariantCulture)
            .Should().Be(string.Empty);
    }
}
