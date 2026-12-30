using Percolator.Domain.Common;

namespace Percolator.Relay.Domain;

/// <summary>
/// Relay-local VO carrying the §3.8 H-1 Kestrel/HTTP-2/gRPC bounds. Carries
/// values only — ServeComposition unpacks them onto PeerTransportServerOptions
/// (§6 T1B/T3A); this type holds no reference to transport options and exposes
/// no ApplyTo. An unset (<see langword="null"/>) bound resolves to the
/// documented relay default — a public relay is always bounded; framework
/// "unset" semantics are reserved for embedded (non-public) hosts.
/// </summary>
internal sealed record TransportLimits
{
    public const int DefaultMaxConcurrentConnections = 10_000;
    public const int DefaultMaxStreamsPerConnection = 100;
    public const int DefaultInitialConnectionWindowSize = 128 * 1024;
    public const int DefaultInitialStreamWindowSize = 96 * 1024;
    public const int DefaultMaxReceiveMessageSize = 4 * 1024 * 1024;
    public const int DefaultMaxRequestHeaderCount = 100;
    public const int DefaultMaxRequestHeadersTotalSize = 32 * 1024;
    public static readonly TimeSpan DefaultKeepAlivePingDelay = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan DefaultKeepAlivePingTimeout = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan DefaultRequestHeadersTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultKeepAliveTimeout = TimeSpan.FromSeconds(130);
    public static readonly TimeSpan DefaultTlsHandshakeTimeout = TimeSpan.FromSeconds(10);

    public int MaxConcurrentConnections { get; }
    public int MaxStreamsPerConnection { get; }
    public int InitialConnectionWindowSize { get; }
    public int InitialStreamWindowSize { get; }
    public int MaxReceiveMessageSize { get; }
    public TimeSpan KeepAlivePingDelay { get; }
    public TimeSpan KeepAlivePingTimeout { get; }
    public TimeSpan RequestHeadersTimeout { get; }
    public TimeSpan KeepAliveTimeout { get; }
    public int MaxRequestHeaderCount { get; }
    public int MaxRequestHeadersTotalSize { get; }
    public TimeSpan TlsHandshakeTimeout { get; }

    private TransportLimits(
        int maxConcurrentConnections,
        int maxStreamsPerConnection,
        int initialConnectionWindowSize,
        int initialStreamWindowSize,
        int maxReceiveMessageSize,
        TimeSpan keepAlivePingDelay,
        TimeSpan keepAlivePingTimeout,
        TimeSpan requestHeadersTimeout,
        TimeSpan keepAliveTimeout,
        int maxRequestHeaderCount,
        int maxRequestHeadersTotalSize,
        TimeSpan tlsHandshakeTimeout)
    {
        MaxConcurrentConnections = maxConcurrentConnections;
        MaxStreamsPerConnection = maxStreamsPerConnection;
        InitialConnectionWindowSize = initialConnectionWindowSize;
        InitialStreamWindowSize = initialStreamWindowSize;
        MaxReceiveMessageSize = maxReceiveMessageSize;
        KeepAlivePingDelay = keepAlivePingDelay;
        KeepAlivePingTimeout = keepAlivePingTimeout;
        RequestHeadersTimeout = requestHeadersTimeout;
        KeepAliveTimeout = keepAliveTimeout;
        MaxRequestHeaderCount = maxRequestHeaderCount;
        MaxRequestHeadersTotalSize = maxRequestHeadersTotalSize;
        TlsHandshakeTimeout = tlsHandshakeTimeout;
    }

    public static DomainResult<TransportLimits> Create(
        int? maxConcurrentConnections = null,
        int? maxStreamsPerConnection = null,
        int? initialConnectionWindowSize = null,
        int? initialStreamWindowSize = null,
        int? maxReceiveMessageSize = null,
        TimeSpan? keepAlivePingDelay = null,
        TimeSpan? keepAlivePingTimeout = null,
        TimeSpan? requestHeadersTimeout = null,
        TimeSpan? keepAliveTimeout = null,
        int? maxRequestHeaderCount = null,
        int? maxRequestHeadersTotalSize = null,
        TimeSpan? tlsHandshakeTimeout = null)
    {
        if (maxConcurrentConnections is <= 0)
        {
            return Invalid(nameof(MaxConcurrentConnections));
        }

        if (maxStreamsPerConnection is <= 0)
        {
            return Invalid(nameof(MaxStreamsPerConnection));
        }

        if (initialConnectionWindowSize is <= 0)
        {
            return Invalid(nameof(InitialConnectionWindowSize));
        }

        if (initialStreamWindowSize is <= 0)
        {
            return Invalid(nameof(InitialStreamWindowSize));
        }

        if (maxReceiveMessageSize is <= 0)
        {
            return Invalid(nameof(MaxReceiveMessageSize));
        }

        if (IsSetAndNonPositive(keepAlivePingDelay))
        {
            return Invalid(nameof(KeepAlivePingDelay));
        }

        if (IsSetAndNonPositive(keepAlivePingTimeout))
        {
            return Invalid(nameof(KeepAlivePingTimeout));
        }

        if (IsSetAndNonPositive(requestHeadersTimeout))
        {
            return Invalid(nameof(RequestHeadersTimeout));
        }

        if (IsSetAndNonPositive(keepAliveTimeout))
        {
            return Invalid(nameof(KeepAliveTimeout));
        }

        if (maxRequestHeaderCount is <= 0)
        {
            return Invalid(nameof(MaxRequestHeaderCount));
        }

        if (maxRequestHeadersTotalSize is <= 0)
        {
            return Invalid(nameof(MaxRequestHeadersTotalSize));
        }

        if (IsSetAndNonPositive(tlsHandshakeTimeout))
        {
            return Invalid(nameof(TlsHandshakeTimeout));
        }

        return DomainResult<TransportLimits>.Success(new TransportLimits(
            maxConcurrentConnections ?? DefaultMaxConcurrentConnections,
            maxStreamsPerConnection ?? DefaultMaxStreamsPerConnection,
            initialConnectionWindowSize ?? DefaultInitialConnectionWindowSize,
            initialStreamWindowSize ?? DefaultInitialStreamWindowSize,
            maxReceiveMessageSize ?? DefaultMaxReceiveMessageSize,
            keepAlivePingDelay ?? DefaultKeepAlivePingDelay,
            keepAlivePingTimeout ?? DefaultKeepAlivePingTimeout,
            requestHeadersTimeout ?? DefaultRequestHeadersTimeout,
            keepAliveTimeout ?? DefaultKeepAliveTimeout,
            maxRequestHeaderCount ?? DefaultMaxRequestHeaderCount,
            maxRequestHeadersTotalSize ?? DefaultMaxRequestHeadersTotalSize,
            tlsHandshakeTimeout ?? DefaultTlsHandshakeTimeout));
    }

    private static bool IsSetAndNonPositive(TimeSpan? value) =>
        value.HasValue && value.Value <= TimeSpan.Zero;

    private static DomainResult<TransportLimits> Invalid(string name) =>
        DomainResult<TransportLimits>.Failure(new DomainError(
            RelayHostErrorCodes.ConfigInvalid,
            $"Transport limit '{name}' must be positive when set."));
}
