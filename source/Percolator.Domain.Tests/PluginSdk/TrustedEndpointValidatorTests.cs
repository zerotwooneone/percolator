using Percolator.Domain.Delivery.ValueObjects;
using Percolator.PluginSdk.Security;

namespace Percolator.Domain.Tests.PluginSdk;

[TestFixture]
public class TrustedEndpointValidatorTests
{
    private static readonly RelayEndpoint ChannelRelay = RelayEndpoint.Parse("percolator://relay.example.com:5100");
    private static readonly IReadOnlyList<RelayEndpoint> LinkedRelays = new[]
    {
        RelayEndpoint.Parse("percolator://relay.example.com:5100"),
        RelayEndpoint.Parse("percolator://backup.example.org")
    };

    [TestCase("not a uri")]
    [TestCase("ftp://relay.example.com/file")]
    [TestCase("http://relay.example.com/")]
    [TestCase("https://localhost/avatar.png")]
    [TestCase("https://0.0.0.0/avatar.png")]
    [TestCase("https://[::]/avatar.png")]
    [TestCase("https://127.0.0.1/avatar.png")]
    [TestCase("https://127.5.3.9/avatar.png")]
    [TestCase("https://[::1]/avatar.png")]
    [TestCase("https://169.254.169.254/latest/meta-data")]
    [TestCase("https://[fe80::1]/avatar.png")]
    [TestCase("https://[fd00::1]/blob")]
    [TestCase("https://10.0.0.4/blob")]
    [TestCase("https://172.16.0.9/blob")]
    [TestCase("https://172.31.255.255/blob")]
    [TestCase("https://192.168.1.10/blob")]
    public void Validate_BlockedSsrfCases_AreBlocked(string rawUri)
    {
        var result = TrustedEndpointValidator.Validate(rawUri, ChannelRelay, LinkedRelays);

        result.Should().Be(EndpointValidationResult.BlockedSsrf);
    }

    [TestCase("percolator://relay.example.com:5100")]
    [TestCase("percolator://backup.example.org")]
    [TestCase("percolator://backup.example.org:9999")]
    [TestCase("https://relay.example.com:5100/some/path")]
    public void Validate_TrustedRelayMatches_AreAllowedTrusted(string rawUri)
    {
        var result = TrustedEndpointValidator.Validate(rawUri, ChannelRelay, LinkedRelays);

        result.Should().Be(EndpointValidationResult.AllowedTrusted);
    }

    [TestCase("https://cdn.example.net/avatar.png")]
    [TestCase("percolator://unknown-relay.example.net:5100")]
    [TestCase("https://relay.example.com:5101/other")] // trusted host but wrong port
    public void Validate_UnknownPublicUris_RequireUserConsent(string rawUri)
    {
        var result = TrustedEndpointValidator.Validate(rawUri, ChannelRelay, LinkedRelays);

        result.Should().Be(EndpointValidationResult.RequiresUserConsent);
    }

    [Test]
    public void Validate_PrivateLanUri_WhenDevFlagEnabled_RequiresConsentInsteadOfBlocking()
    {
        var result = TrustedEndpointValidator.Validate(
            "https://192.168.1.10/blob",
            ChannelRelay,
            LinkedRelays,
            allowPrivateLanInDev: true);

        result.Should().Be(EndpointValidationResult.RequiresUserConsent);
    }

    [Test]
    public void Validate_TrustedLanRelay_IsAllowedTrustedDespitePrivateIp()
    {
        var lanRelay = RelayEndpoint.Parse("percolator://192.168.1.20:5100");

        var result = TrustedEndpointValidator.Validate(
            "percolator://192.168.1.20:5100",
            lanRelay,
            new[] { lanRelay });

        result.Should().Be(EndpointValidationResult.AllowedTrusted);
    }

    [Test]
    public void Validate_HttpsUriOnImplicitDefaultPort_DoesNotMatchCanonicalPortRelay()
    {
        // DEC-CANONICAL-PORT-RANGE: trusted relays can only live on 5100–5199, so an
        // https:// URI on its implicit default port (443) can never match a canonical relay.
        var canonicalRelay = RelayEndpoint.FromHostAndPort("relay.example.com", 5100);

        var result = TrustedEndpointValidator.Validate(
            "https://relay.example.com/blob",
            canonicalRelay,
            new[] { canonicalRelay });

        result.Should().Be(EndpointValidationResult.RequiresUserConsent);
    }
}
