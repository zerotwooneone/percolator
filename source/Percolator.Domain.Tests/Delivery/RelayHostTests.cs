using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Domain.Tests.Delivery;

[TestFixture]
public class RelayHostTests
{
    [TestCase("relay.example.com", "relay.example.com")]
    [TestCase("10.0.0.1", "10.0.0.1")]
    [TestCase("localhost", "localhost")]
    [TestCase("::1", "::1")]
    [TestCase("2001:db8::1", "2001:db8::1")]
    [TestCase("[::1]", "::1")]
    [TestCase("[2001:db8::1]", "2001:db8::1")]
    public void Create_ValidHost_ReturnsNormalizedValue(string input, string expected)
    {
        var result = RelayHost.Create(input);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Value.Should().Be(expected);
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("host:5100")]
    [TestCase("10.0.0.1:5100")]
    [TestCase("percolator://host")]
    [TestCase("not a host")]
    [TestCase("host/endpoint")]
    public void Create_InvalidHost_ReturnsFailure(string? input)
    {
        var result = RelayHost.Create(input);

        result.IsFailure.Should().BeTrue();
    }

    [Test]
    public void Create_Null_ReturnsFailure()
    {
        RelayHost.Create(null).IsFailure.Should().BeTrue();
    }

    [Test]
    public void ToString_IPv6_Rebrackets()
    {
        RelayHost.Create("::1").Value!.ToString().Should().Be("[::1]");
    }

    [Test]
    public void ToString_Dns_StaysBare()
    {
        RelayHost.Create("relay.example.com").Value!.ToString().Should().Be("relay.example.com");
    }

    [Test]
    public void IsIPv6_DetectsLiteral()
    {
        RelayHost.Create("::1").Value!.IsIPv6.Should().BeTrue();
        RelayHost.Create("10.0.0.1").Value!.IsIPv6.Should().BeFalse();
    }
}
