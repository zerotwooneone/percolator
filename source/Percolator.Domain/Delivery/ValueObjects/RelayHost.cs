using Percolator.Domain.Common;

namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Strongly typed value object for a relay host name or address without a port.
/// Validated via <see cref="Uri.CheckHostName"/> (DNS / IPv4 / IPv6 all accepted —
/// bare IPv6 literals like <c>::1</c> are valid, port-suffixed input is rejected).
/// Bracketed IPv6 input is normalized to the bare literal; <see cref="ToString"/>
/// re-adds brackets for display/interpolation.
/// </summary>
public sealed record RelayHost
{
    /// <summary>Normalized host: DNS name, IPv4 literal, or bare (unbracketed) IPv6 literal.</summary>
    public string Value { get; }

    /// <summary>True when <see cref="Value"/> is an IPv6 literal.</summary>
    public bool IsIPv6 => Value.Contains(':');

    private RelayHost(string value)
    {
        Value = value;
    }

    public static DomainResult<RelayHost> Create(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return DomainResult<RelayHost>.Failure(new DomainError(
                "INVALID_RELAY_HOST", "Relay host cannot be null, empty, or whitespace."));
        }

        var trimmed = host.Trim();

        // Normalize bracketed IPv6 to the bare literal.
        if (trimmed.Length > 2 && trimmed.StartsWith('[') && trimmed.EndsWith(']'))
        {
            trimmed = trimmed[1..^1];
        }

        // CheckHostName rejects port-suffixed input ("host:5100" → Unknown) while
        // accepting DNS names, IPv4 literals, and bare IPv6 literals.
        var kind = Uri.CheckHostName(trimmed);
        if (kind == UriHostNameType.Unknown)
        {
            return DomainResult<RelayHost>.Failure(new DomainError(
                "INVALID_RELAY_HOST", $"'{trimmed}' is not a valid DNS name, IPv4, or IPv6 address."));
        }

        // Hosts are canonical lowercase so record equality is a true endpoint comparison.
        return DomainResult<RelayHost>.Success(new RelayHost(trimmed.ToLowerInvariant()));
    }

    /// <summary>Display/interpolation form — re-brackets IPv6 literals.</summary>
    public override string ToString() => IsIPv6 ? $"[{Value}]" : Value;
}
