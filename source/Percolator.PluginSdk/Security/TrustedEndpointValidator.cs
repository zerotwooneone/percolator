using System.Net;
using System.Net.Sockets;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.PluginSdk.Security;

/// <summary>
/// Classification of a peer-supplied endpoint URI by the
/// <see cref="TrustedEndpointValidator"/>.
/// </summary>
public enum EndpointValidationResult
{
    /// <summary>
    /// The endpoint is blocked unconditionally: disallowed scheme, loopback, link-local,
    /// or RFC1918 private address (unless explicitly allowed in dev). Drop the endpoint.
    /// </summary>
    BlockedSsrf = 0,

    /// <summary>
    /// The endpoint exactly matches the channel's relay or a user-linked relay. Safe to use
    /// without additional consent.
    /// </summary>
    AllowedTrusted = 1,

    /// <summary>
    /// The endpoint is a syntactically valid public URI but is not a trusted relay. Store it
    /// without auto-fetching; explicit user consent is required before dialing.
    /// </summary>
    RequiresUserConsent = 2
}

/// <summary>
/// Synchronous pure validator for peer-supplied endpoint URIs (profile
/// <c>source_endpoint</c>, blob <c>relay_endpoint_uri</c>, pipe endpoints), guarding against
/// SSRF and recipient-IP leaks per <c>HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK</c>.
/// Only literal IPs are classified; DNS-resolved IP re-validation at connect time is enforced
/// in the infrastructure layer.
/// </summary>
public static class TrustedEndpointValidator
{
    /// <summary>
    /// Validates <paramref name="rawUri"/> against the SSRF blocklist and the trusted relay set.
    /// Trusted-relay matching is evaluated before private-IP blocking: a relay the user has
    /// explicitly linked is a trust anchor even when it lives on a LAN address.
    /// </summary>
    public static EndpointValidationResult Validate(
        string rawUri,
        RelayEndpoint? channelRelayEndpoint,
        IReadOnlyList<RelayEndpoint> linkedRelays,
        bool allowPrivateLanInDev = false)
    {
        if (string.IsNullOrWhiteSpace(rawUri) || !Uri.TryCreate(rawUri.Trim(), UriKind.Absolute, out var uri))
        {
            return EndpointValidationResult.BlockedSsrf;
        }

        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            && !uri.Scheme.Equals("percolator", StringComparison.OrdinalIgnoreCase))
        {
            return EndpointValidationResult.BlockedSsrf;
        }

        if (MatchesTrusted(uri, channelRelayEndpoint) || (linkedRelays?.Any(r => MatchesTrusted(uri, r)) ?? false))
        {
            return EndpointValidationResult.AllowedTrusted;
        }

        if (IsBlockedHost(uri.Host, allowPrivateLanInDev))
        {
            return EndpointValidationResult.BlockedSsrf;
        }

        return EndpointValidationResult.RequiresUserConsent;
    }

    private static bool MatchesTrusted(Uri uri, RelayEndpoint? trusted)
    {
        if (trusted is null)
        {
            return false;
        }

        if (!uri.Host.Equals(trusted.Host, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // A trusted endpoint with an explicit port requires an exact port match; when the relay
        // endpoint carries no port, any port on the same host matches.
        if (trusted.Port.HasValue)
        {
            return uri.Port == trusted.Port.Value;
        }

        return true;
    }

    private static bool IsBlockedHost(string host, bool allowPrivateLanInDev)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Normalize bracketed IPv6 hosts produced by System.Uri.
        var trimmedHost = host.TrimStart('[').TrimEnd(']');

        if (!IPAddress.TryParse(trimmedHost, out var ip))
        {
            // Non-IP hostnames cannot be classified synchronously; they pass through to
            // consent/trust evaluation. Connect-time re-validation covers DNS rebinding.
            return false;
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.Equals(IPAddress.IPv6None) || ip.IsIPv6LinkLocal)
            {
                return true;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }
            else
            {
                var v6Bytes = ip.GetAddressBytes();
                return !allowPrivateLanInDev && (v6Bytes[0] & 0xFE) == 0xFC;
            }
        }

        var bytes = ip.GetAddressBytes();
        if (bytes.Length != 4)
        {
            return false;
        }

        // Unspecified 0.0.0.0/8 and loopback 127.0.0.0/8.
        if (bytes[0] == 0 || bytes[0] == 127)
        {
            return true;
        }

        // Link-local 169.254.0.0/16.
        if (bytes[0] == 169 && bytes[1] == 254)
        {
            return true;
        }

        if (allowPrivateLanInDev)
        {
            return false;
        }

        // RFC1918: 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16.
        if (bytes[0] == 10)
        {
            return true;
        }

        if (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
        {
            return true;
        }

        if (bytes[0] == 192 && bytes[1] == 168)
        {
            return true;
        }

        return false;
    }
}
