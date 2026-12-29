using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Domain;

[TestFixture]
public class MountedFilePathTests
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Create_WhenEmptyOrWhitespace_ReturnsConfigInvalid(string? value)
    {
        var result = MountedFilePath.Create(value);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("relative/path/key.pem")]
    [TestCase("key.pem")]
    [TestCase("./key.pem")]
    [TestCase("../secrets/key.pem")]
    [TestCase("~/secrets/key.pem")]
    public void Create_WhenNotRooted_ReturnsConfigInvalid(string value)
    {
        var result = MountedFilePath.Create(value);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("/etc/percolator/key.pem")]
    [TestCase("/var/lib/percolator/secrets/server-secret-params.bin")]
    public void Create_WhenRooted_SucceedsAndCarriesPath(string value)
    {
        var result = MountedFilePath.Create(value);

        result.IsSuccess.Should().BeTrue();
        result.Value.Path.Should().Be(value);
    }
}
