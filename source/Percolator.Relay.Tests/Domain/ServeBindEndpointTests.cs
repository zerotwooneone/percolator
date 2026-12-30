using System.Net;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Domain;

[TestFixture]
public class ServeBindEndpointTests
{
    [TestCase("0.0.0.0", "5100")]
    [TestCase("127.0.0.1", "5101")]
    [TestCase("::", "5199")]
    [TestCase("::1", "5150")]
    public void Parse_WithValidAddressAndExplicitPort_Succeeds(string bindAddress, string port)
    {
        var result = ServeBindEndpoint.Parse(bindAddress, port);

        result.IsSuccess.Should().BeTrue();
        result.Value.Address.Should().Be(IPAddress.Parse(bindAddress));
        result.Value.Port.Value.Should().Be(int.Parse(port));
    }

    [TestCase("0.0.0.0", "5099")]
    [TestCase("0.0.0.0", "5200")]
    [TestCase("127.0.0.1", "443")]
    [TestCase("::", "65535")]
    public void Parse_WithPortOutsideCanonicalRange_ReturnsConfigInvalid(string bindAddress, string port)
    {
        var result = ServeBindEndpoint.Parse(bindAddress, port);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("0.0.0.0", "0")]
    [TestCase("::", "0")]
    public void Parse_WithPortZero_ReturnsConfigInvalid_EphemeralNotAllowedForServing(string bindAddress, string port)
    {
        var result = ServeBindEndpoint.Parse(bindAddress, port);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("0.0.0.0", "-1")]
    [TestCase("0.0.0.0", "65536")]
    [TestCase("0.0.0.0", "not-a-port")]
    [TestCase("0.0.0.0", "")]
    [TestCase("0.0.0.0", null)]
    public void Parse_WithMalformedOrMissingPort_ReturnsConfigInvalid(string bindAddress, string? port)
    {
        var result = ServeBindEndpoint.Parse(bindAddress, port);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("not-an-address", "5100")]
    [TestCase("", "5100")]
    [TestCase(null, "5100")]
    public void Parse_WithMalformedOrMissingAddress_ReturnsConfigInvalid(string? bindAddress, string port)
    {
        var result = ServeBindEndpoint.Parse(bindAddress, port);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
    }
}
