using System.Net;
using System.Net.Sockets;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Strongly typed value object representing the network address of a Percolator Relay node.
/// Enforces domain validation, supports host/port parsing and URI interoperability,
/// and eliminates primitive obsession (no implicit/explicit cast operators).
/// </summary>
public sealed record RelayEndpoint
{
    /// <summary>The URI scheme required for Percolator relay endpoints.</summary>
    public const string Scheme = "percolator";

    /// <summary>The scheme prefix including the URI authority separator (<c>percolator://</c>).</summary>
    public const string SchemePrefix = Scheme + "://";

    public string Value { get; }
    public string Host { get; }
    public int? Port { get; }

    private RelayEndpoint(string value, string host, int? port)
    {
        Value = value;
        Host = host;
        Port = port;
    }

    public static DomainResult<RelayEndpoint> Create(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return DomainResult<RelayEndpoint>.Failure(new DomainError(
                "INVALID_RELAY_ENDPOINT", "Relay endpoint cannot be null, empty, or whitespace."));
        }

        var trimmed = endpoint.Trim();

        if (trimmed.Contains("://"))
        {
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                return DomainResult<RelayEndpoint>.Failure(new DomainError(
                    "INVALID_RELAY_ENDPOINT", "Relay endpoint is not a valid URI."));
            }

            if (!uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase))
            {
                return DomainResult<RelayEndpoint>.Failure(new DomainError(
                    "INVALID_RELAY_SCHEME", $"Invalid scheme '{uri.Scheme}'. Only '{SchemePrefix}' is supported."));
            }

            if (uri.Port == 0)
            {
                return DomainResult<RelayEndpoint>.Failure(new DomainError(
                    "INVALID_RELAY_PORT", "Port '0' in relay endpoint is not usable — omit the port or supply a canonical one."));
            }

            if (uri.Port > 0 && !PortRange.DefaultDynamicRange.Contains(uri.Port))
            {
                return NonCanonicalPort(uri.Port);
            }

            var host = uri.Host.ToLowerInvariant();
            var port = uri.Port > 0 ? (int?)uri.Port : null;
            var formattedHost = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
            var normalizedValue = port.HasValue ? $"{SchemePrefix}{formattedHost}:{port.Value}" : $"{SchemePrefix}{formattedHost}";
            return DomainResult<RelayEndpoint>.Success(new RelayEndpoint(normalizedValue, host, port));
        }

        if (trimmed.StartsWith('[') && trimmed.IndexOf(']') is var closingBracket && closingBracket > 0)
        {
            var hostPart = trimmed.Substring(1, closingBracket - 1).ToLowerInvariant();
            if (closingBracket + 1 < trimmed.Length && trimmed[closingBracket + 1] == ':')
            {
                var portPart = trimmed.Substring(closingBracket + 2);
                if (int.TryParse(portPart, out var port) && port is >= 1 and <= 65535)
                {
                    if (!PortRange.DefaultDynamicRange.Contains(port))
                    {
                        return NonCanonicalPort(port);
                    }

                    return DomainResult<RelayEndpoint>.Success(new RelayEndpoint($"{SchemePrefix}[{hostPart}]:{port}", hostPart, port));
                }

                return DomainResult<RelayEndpoint>.Failure(new DomainError(
                    "INVALID_RELAY_PORT", $"Port '{portPart}' in relay endpoint must be an integer between 1 and 65535."));
            }

            return DomainResult<RelayEndpoint>.Success(new RelayEndpoint($"{SchemePrefix}[{hostPart}]", hostPart, null));
        }

        var colonIndex = trimmed.LastIndexOf(':');
        if (colonIndex > 0 && colonIndex < trimmed.Length - 1)
        {
            if (trimmed.IndexOf(':') == colonIndex)
            {
                var hostPart = trimmed.Substring(0, colonIndex).ToLowerInvariant();
                var portPart = trimmed.Substring(colonIndex + 1);

                if (int.TryParse(portPart, out var port) && port is >= 1 and <= 65535)
                {
                    if (!PortRange.DefaultDynamicRange.Contains(port))
                    {
                        return NonCanonicalPort(port);
                    }

                    return DomainResult<RelayEndpoint>.Success(new RelayEndpoint($"{SchemePrefix}{hostPart}:{port}", hostPart, port));
                }

                return DomainResult<RelayEndpoint>.Failure(new DomainError(
                    "INVALID_RELAY_PORT", $"Port '{portPart}' in relay endpoint must be an integer between 1 and 65535."));
            }
        }

        if (trimmed.IndexOf(':') >= 0)
        {
            // Multiple colons without brackets: either a bare IPv6 literal host
            // (a port cannot be expressed unbracketed) or malformed input. The
            // bare-host path must not swallow it — an unbracketed "v6:tail" would
            // otherwise produce a corrupted normalized endpoint.
            if (IPAddress.TryParse(trimmed, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var v6Host = trimmed.ToLowerInvariant();
                return DomainResult<RelayEndpoint>.Success(new RelayEndpoint($"{SchemePrefix}[{v6Host}]", v6Host, null));
            }

            return DomainResult<RelayEndpoint>.Failure(new DomainError(
                "INVALID_RELAY_ENDPOINT", "IPv6 relay endpoints must be bracketed, e.g. percolator://[::1]:5100."));
        }

        var bareHost = trimmed.ToLowerInvariant();
        return DomainResult<RelayEndpoint>.Success(new RelayEndpoint($"{SchemePrefix}{bareHost}", bareHost, null));
    }

    private static DomainResult<RelayEndpoint> NonCanonicalPort(int port) =>
        DomainResult<RelayEndpoint>.Failure(new DomainError(
            "NON_CANONICAL_RELAY_PORT",
            $"Port {port} is outside the canonical relay range {PortRange.DefaultDynamicRange.MinPort}-{PortRange.DefaultDynamicRange.MaxPort}."));

    public static RelayEndpoint Parse(string endpoint)
    {
        var result = Create(endpoint);
        if (result.IsFailure)
        {
            throw new ArgumentException(result.Error.Description, nameof(endpoint));
        }

        return result.Value!;
    }

    public static RelayEndpoint FromHostAndPort(string host, int port)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException("Host cannot be null or whitespace.", nameof(host));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");
        }

        if (!PortRange.DefaultDynamicRange.Contains(port))
        {
            throw new ArgumentOutOfRangeException(nameof(port),
                $"Port {port} is outside the canonical relay range {PortRange.DefaultDynamicRange.MinPort}-{PortRange.DefaultDynamicRange.MaxPort}.");
        }

        var trimmedHost = host.Trim().ToLowerInvariant();
        var formattedHost = trimmedHost.Contains(':') && !trimmedHost.StartsWith('[') ? $"[{trimmedHost}]" : trimmedHost;
        return new RelayEndpoint($"{SchemePrefix}{formattedHost}:{port}", trimmedHost, port);
    }

    public static RelayEndpoint FromUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return Parse(uri.ToString());
    }

    /// <summary>
    /// Scheme-less host[:port] rendering — re-brackets IPv6 literals
    /// (e.g. <c>[::1]:5100</c>). Use this instead of hand-formatting host/port at call sites.
    /// </summary>
    public string HostPort
    {
        get
        {
            var formattedHost = Host.Contains(':') ? $"[{Host}]" : Host;
            return Port.HasValue ? $"{formattedHost}:{Port.Value}" : formattedHost;
        }
    }

    public Uri ToUri() => new(Value);

    public override string ToString() => Value;
}
