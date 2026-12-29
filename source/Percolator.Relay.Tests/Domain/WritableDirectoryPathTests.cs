using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Domain;

[TestFixture]
public class WritableDirectoryPathTests
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Create_WhenEmptyOrWhitespace_ReturnsConfigInvalid(string? value)
    {
        var result = WritableDirectoryPath.Create(value);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("var/lib/blobs")]
    [TestCase("blobs")]
    [TestCase("./blobs")]
    [TestCase("../blobs")]
    public void Create_WhenNotRooted_ReturnsConfigInvalid(string value)
    {
        var result = WritableDirectoryPath.Create(value);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("/var/lib/percolator/blobs")]
    [TestCase("/srv/chunks")]
    public void Create_WhenRooted_SucceedsAndCarriesPath(string value)
    {
        var result = WritableDirectoryPath.Create(value);

        result.IsSuccess.Should().BeTrue();
        result.Value.Path.Should().Be(value);
    }
}
