using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Domain;

[TestFixture]
public class TransportLimitsTests
{
    [Test]
    public void Create_WhenAllBoundsUnset_SucceedsWithDocumentedDefaults()
    {
        var result = TransportLimits.Create();

        result.IsSuccess.Should().BeTrue();
        result.Value.MaxConcurrentConnections.Should().Be(TransportLimits.DefaultMaxConcurrentConnections);
        result.Value.MaxStreamsPerConnection.Should().Be(TransportLimits.DefaultMaxStreamsPerConnection);
        result.Value.InitialConnectionWindowSize.Should().Be(TransportLimits.DefaultInitialConnectionWindowSize);
        result.Value.InitialStreamWindowSize.Should().Be(TransportLimits.DefaultInitialStreamWindowSize);
        result.Value.MaxReceiveMessageSize.Should().Be(TransportLimits.DefaultMaxReceiveMessageSize);
        result.Value.KeepAlivePingDelay.Should().Be(TransportLimits.DefaultKeepAlivePingDelay);
        result.Value.KeepAlivePingTimeout.Should().Be(TransportLimits.DefaultKeepAlivePingTimeout);
        result.Value.RequestHeadersTimeout.Should().Be(TransportLimits.DefaultRequestHeadersTimeout);
        result.Value.KeepAliveTimeout.Should().Be(TransportLimits.DefaultKeepAliveTimeout);
        result.Value.MaxRequestHeaderCount.Should().Be(TransportLimits.DefaultMaxRequestHeaderCount);
        result.Value.MaxRequestHeadersTotalSize.Should().Be(TransportLimits.DefaultMaxRequestHeadersTotalSize);
        result.Value.TlsHandshakeTimeout.Should().Be(TransportLimits.DefaultTlsHandshakeTimeout);
    }

    [Test]
    public void Create_WithAllBoundsSet_SucceedsAndCarriesValues()
    {
        var result = TransportLimits.Create(
            maxConcurrentConnections: 2000,
            maxStreamsPerConnection: 512,
            initialConnectionWindowSize: 16 * 1024 * 1024,
            initialStreamWindowSize: 1024 * 1024,
            maxReceiveMessageSize: 8 * 1024 * 1024,
            keepAlivePingDelay: TimeSpan.FromSeconds(30),
            keepAlivePingTimeout: TimeSpan.FromSeconds(20));

        result.IsSuccess.Should().BeTrue();
        result.Value.MaxConcurrentConnections.Should().Be(2000);
        result.Value.MaxStreamsPerConnection.Should().Be(512);
        result.Value.InitialConnectionWindowSize.Should().Be(16 * 1024 * 1024);
        result.Value.InitialStreamWindowSize.Should().Be(1024 * 1024);
        result.Value.MaxReceiveMessageSize.Should().Be(8 * 1024 * 1024);
        result.Value.KeepAlivePingDelay.Should().Be(TimeSpan.FromSeconds(30));
        result.Value.KeepAlivePingTimeout.Should().Be(TimeSpan.FromSeconds(20));
    }

    [TestCase(0)]
    [TestCase(-128)]
    public void Create_WhenMaxConcurrentConnectionsNonPositive_ReturnsConfigInvalid(int bound) =>
        AssertConfigInvalid(TransportLimits.Create(maxConcurrentConnections: bound));

    [TestCase(0)]
    [TestCase(-1)]
    public void Create_WhenMaxStreamsPerConnectionNonPositive_ReturnsConfigInvalid(int bound) =>
        AssertConfigInvalid(TransportLimits.Create(maxStreamsPerConnection: bound));

    [TestCase(0)]
    [TestCase(-65535)]
    public void Create_WhenInitialConnectionWindowSizeNonPositive_ReturnsConfigInvalid(int bound) =>
        AssertConfigInvalid(TransportLimits.Create(initialConnectionWindowSize: bound));

    [TestCase(0)]
    [TestCase(-1)]
    public void Create_WhenInitialStreamWindowSizeNonPositive_ReturnsConfigInvalid(int bound) =>
        AssertConfigInvalid(TransportLimits.Create(initialStreamWindowSize: bound));

    [TestCase(0)]
    [TestCase(-1024)]
    public void Create_WhenMaxReceiveMessageSizeNonPositive_ReturnsConfigInvalid(int bound) =>
        AssertConfigInvalid(TransportLimits.Create(maxReceiveMessageSize: bound));

    [TestCase(0)]
    [TestCase(-30)]
    public void Create_WhenKeepAlivePingDelayNonPositive_ReturnsConfigInvalid(int seconds) =>
        AssertConfigInvalid(TransportLimits.Create(keepAlivePingDelay: TimeSpan.FromSeconds(seconds)));

    [TestCase(0)]
    [TestCase(-20)]
    public void Create_WhenKeepAlivePingTimeoutNonPositive_ReturnsConfigInvalid(int seconds) =>
        AssertConfigInvalid(TransportLimits.Create(keepAlivePingTimeout: TimeSpan.FromSeconds(seconds)));

    [TestCase(0)]
    [TestCase(-10)]
    public void Create_WhenTlsHandshakeTimeoutNonPositive_ReturnsConfigInvalid(int seconds) =>
        AssertConfigInvalid(TransportLimits.Create(tlsHandshakeTimeout: TimeSpan.FromSeconds(seconds)));

    private static void AssertConfigInvalid(Percolator.Domain.Common.DomainResult<TransportLimits> result)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
    }
}
