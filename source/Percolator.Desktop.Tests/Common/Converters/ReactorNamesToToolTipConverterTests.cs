namespace Percolator.Desktop.Tests.Common.Converters;

using System.Globalization;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Converters;

[TestFixture]
public sealed class ReactorNamesToToolTipConverterTests
{
    [Test]
    public void Convert_NameList_JoinsWithCommas()
    {
        ReactorNamesToToolTipConverter.Instance
            .Convert(new[] { "You", "Alice", "Bob" }, typeof(string), null, CultureInfo.InvariantCulture)
            .Should().Be("You, Alice, Bob");
    }

    [Test]
    public void Convert_NullOrEmpty_ReturnsNull()
    {
        var converter = ReactorNamesToToolTipConverter.Instance;
        converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture)
            .Should().BeNull();
        converter.Convert(new string[0], typeof(string), null, CultureInfo.InvariantCulture)
            .Should().BeNull();
    }

    [Test]
    public void Convert_BlankEntries_FilteredOut()
    {
        ReactorNamesToToolTipConverter.Instance
            .Convert(new[] { "Alice", " ", "", "Bob" }, typeof(string), null, CultureInfo.InvariantCulture)
            .Should().Be("Alice, Bob");
    }

    [Test]
    public void Convert_SingleString_PassesThrough()
    {
        ReactorNamesToToolTipConverter.Instance
            .Convert("Alice", typeof(string), null, CultureInfo.InvariantCulture)
            .Should().Be("Alice");
    }
}
