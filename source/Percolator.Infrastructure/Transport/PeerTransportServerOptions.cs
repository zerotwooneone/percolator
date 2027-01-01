namespace Percolator.Infrastructure.Transport;

using System;
using System.Net;

/// <summary>
/// Options for <see cref="KestrelPeerTransportServer"/>. Every hardening bound
/// defaults to unset so an unconfigured host sees zero behavior change — the
/// Desktop's embedded exchange keeps the framework defaults; the standalone
/// relay overrides them through configuration (PERCOLATOR_RELAY__LIMITS__*).
/// </summary>
public sealed class PeerTransportServerOptions
{
    public IPAddress BindAddress { get; set; } = IPAddress.Loopback;

    /// <summary>
    /// Maximum number of concurrent TCP connections the listener holds.
    /// Null (default) leaves the framework limit untouched (unbounded).
    /// </summary>
    public long? MaxConcurrentConnections { get; set; }

    /// <summary>HTTP/2 connection-level bounds; fields stay unset unless configured.</summary>
    public PeerTransportHttp2Limits Http2 { get; } = new PeerTransportHttp2Limits();

    /// <summary>
    /// Maximum gRPC request message size in bytes.
    /// Null (default) keeps the framework default (4 MiB).
    /// </summary>
    public int? MaxReceiveMessageSize { get; set; }

    /// <summary>
    /// Maximum time the server waits to receive the complete request headers
    /// (<c>KestrelServerLimits.RequestHeadersTimeout</c>). Bounds slow-header
    /// floods. Null (default) keeps the framework default (30 s).
    /// </summary>
    public TimeSpan? RequestHeadersTimeout { get; set; }

    /// <summary>
    /// Maximum idle time a keep-alive connection may remain open without
    /// servicing a request (<c>KestrelServerLimits.KeepAliveTimeout</c>).
    /// Null (default) keeps the framework default (130 s).
    /// </summary>
    public TimeSpan? KeepAliveTimeout { get; set; }

    /// <summary>
    /// Maximum number of request headers accepted
    /// (<c>KestrelServerLimits.MaxRequestHeaderCount</c>).
    /// Null (default) keeps the framework default (100).
    /// </summary>
    public int? MaxRequestHeaderCount { get; set; }

    /// <summary>
    /// Maximum combined size of all request headers in bytes
    /// (<c>KestrelServerLimits.MaxRequestHeadersTotalSize</c>).
    /// Null (default) keeps the framework default (32 KiB).
    /// </summary>
    public int? MaxRequestHeadersTotalSize { get; set; }

    /// <summary>
    /// Maximum time allowed for the TLS handshake to complete
    /// (<c>HttpsConnectionAdapterOptions.HandshakeTimeout</c>). Bounds
    /// slow-handshake connection pinning. Null (default) keeps the
    /// framework default (10 s).
    /// </summary>
    public TimeSpan? TlsHandshakeTimeout { get; set; }
}

/// <summary>
/// HTTP/2 bounds for <see cref="PeerTransportServerOptions"/>. All fields default
/// to unset; configured values are applied verbatim to
/// <c>KestrelServerLimits.Http2</c>.
/// </summary>
public sealed class PeerTransportHttp2Limits
{
    /// <summary>Max concurrent HTTP/2 streams per connection (framework default 100).</summary>
    public int? MaxStreamsPerConnection { get; set; }

    /// <summary>Connection-level flow-control window in bytes (framework default 128 KiB).</summary>
    public int? InitialConnectionWindowSize { get; set; }

    /// <summary>Per-stream flow-control window in bytes (framework default 96 KiB).</summary>
    public int? InitialStreamWindowSize { get; set; }

    /// <summary>Delay between keep-alive pings (framework default: pings disabled).</summary>
    public TimeSpan? KeepAlivePingDelay { get; set; }

    /// <summary>Keep-alive ping acknowledgement timeout (framework default 20 s).</summary>
    public TimeSpan? KeepAlivePingTimeout { get; set; }
}
