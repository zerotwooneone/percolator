using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Domain.Tests.Delivery;

[TestFixture]
public class RelayEndpointTests
{
    [TestCase("localhost:5100", "localhost", 5100, "percolator://localhost:5100")]
    [TestCase("127.0.0.1:5150", "127.0.0.1", 5150, "percolator://127.0.0.1:5150")]
    [TestCase("relay.example.com:5199", "relay.example.com", 5199, "percolator://relay.example.com:5199")]
    [TestCase("percolator://relay.example.com:5123", "relay.example.com", 5123, "percolator://relay.example.com:5123")]
    [TestCase("percolator://relay.example.com:5199", "relay.example.com", 5199, "percolator://relay.example.com:5199")]
    [TestCase("[::1]:5177", "::1", 5177, "percolator://[::1]:5177")]
    public void Create_ValidHostAndPort_ReturnsSuccessWithExpectedProperties(string input, string expectedHost, int expectedPort, string expectedValue)
    {
        var result = RelayEndpoint.Create(input);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Host.Should().Be(expectedHost);
        result.Value.Port.Should().Be(expectedPort);
        result.Value.Value.Should().Be(expectedValue);
        result.Value.ToString().Should().Be(expectedValue);
    }

    [TestCase("localhost:15003")]
    [TestCase("127.0.0.1:8080")]
    [TestCase("relay.example.com:443")]
    [TestCase("percolator://relay.example.com:8080")]
    [TestCase("percolator://relay.example.com:443")]
    [TestCase("percolator://relay.example.com:5099")]
    [TestCase("percolator://relay.example.com:5200")]
    [TestCase("[::1]:9000")]
    public void Create_PortOutsideCanonicalRange_ReturnsNonCanonicalPortError(string input)
    {
        var result = RelayEndpoint.Create(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("NON_CANONICAL_RELAY_PORT");
    }

    [TestCase("http://relay.example.com:5100")]
    [TestCase("https://relay.example.com:443")]
    [TestCase("relay://relay.example.com:443")]
    public void Create_DisallowedScheme_ReturnsInvalidSchemeError(string input)
    {
        var result = RelayEndpoint.Create(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_RELAY_SCHEME");
    }

    [TestCase("localhost", "localhost", "percolator://localhost")]
    [TestCase("relay.example.com", "relay.example.com", "percolator://relay.example.com")]
    [TestCase("[::1]", "::1", "percolator://[::1]")]
    [TestCase("::1", "::1", "percolator://[::1]")]
    [TestCase("2001:db8::1:9999", "2001:db8::1:9999", "percolator://[2001:db8::1:9999]")]
    public void Create_HostWithoutPort_ReturnsSuccessWithNullPort(string input, string expectedHost, string expectedValue)
    {
        var result = RelayEndpoint.Create(input);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value!.Host.Should().Be(expectedHost);
        result.Value.Port.Should().BeNull();
        result.Value.Value.Should().Be(expectedValue);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("foo:bar:baz")]
    [TestCase("[::1")]
    public void Create_NullOrWhitespace_ReturnsFailure(string? input)
    {
        var result = RelayEndpoint.Create(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_RELAY_ENDPOINT");
    }

    [TestCase("localhost:0")]
    [TestCase("localhost:65536")]
    [TestCase("localhost:-1")]
    [TestCase("localhost:abc")]
    [TestCase("[::1]:99999")]
    [TestCase("percolator://relay.example.com:0")]
    [TestCase("percolator://[::1]:0")]
    public void Create_InvalidPort_ReturnsFailure(string input)
    {
        var result = RelayEndpoint.Create(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_RELAY_PORT");
    }

    [Test]
    public void FromHostAndPort_ValidArguments_ConstructsRelayEndpoint()
    {
        var endpoint = RelayEndpoint.FromHostAndPort("relay.percolator.net", 5144);

        endpoint.Host.Should().Be("relay.percolator.net");
        endpoint.Port.Should().Be(5144);
        endpoint.Value.Should().Be("percolator://relay.percolator.net:5144");
        endpoint.ToUri().Should().Be(new Uri("percolator://relay.percolator.net:5144"));
    }

    [TestCase(443)]
    [TestCase(5099)]
    [TestCase(5200)]
    [TestCase(8080)]
    public void FromHostAndPort_PortOutsideCanonicalRange_Throws(int port)
    {
        var act = () => RelayEndpoint.FromHostAndPort("relay.percolator.net", port);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Test]
    public void FromUri_ValidUri_ConstructsRelayEndpoint()
    {
        var uri = new Uri("percolator://relay.percolator.net:5101");
        var endpoint = RelayEndpoint.FromUri(uri);

        endpoint.Host.Should().Be("relay.percolator.net");
        endpoint.Port.Should().Be(5101);
        endpoint.Value.Should().Be("percolator://relay.percolator.net:5101");
    }

    [Test]
    public void ValueEquality_TwoInstancesWithSameEndpoint_AreEqual()
    {
        var ep1 = RelayEndpoint.Parse("localhost:5103");
        var ep2 = RelayEndpoint.FromHostAndPort("localhost", 5103);

        ep1.Should().Be(ep2);
        (ep1 == ep2).Should().BeTrue();
        ep1.GetHashCode().Should().Be(ep2.GetHashCode());
    }
}
