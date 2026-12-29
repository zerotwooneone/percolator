using Percolator.Domain.Common;

namespace Percolator.Relay.Domain;

/// <summary>
/// Relay-local VO carrying the §3.8 H-1 Kestrel/HTTP-2/gRPC bounds. Carries
/// values only — ServeComposition unpacks them onto PeerTransportServerOptions
/// (§6 T1B/T3A); this type holds no reference to transport options and exposes
/// no ApplyTo. A null bound means unset — the option default applies.
/// </summary>
internal sealed record TransportLimits
{
    public int? MaxConcurrentConnections { get; }
    public int? MaxStreamsPerConnection { get; }
    public int? InitialConnectionWindowSize { get; }
    public int? InitialStreamWindowSize { get; }
    public int? MaxReceiveMessageSize { get; }
    public TimeSpan? KeepAlivePingDelay { get; }
    public TimeSpan? KeepAlivePingTimeout { get; }

    private TransportLimits(
        int? maxConcurrentConnections,
        int? maxStreamsPerConnection,
        int? initialConnectionWindowSize,
        int? initialStreamWindowSize,
        int? maxReceiveMessageSize,
        TimeSpan? keepAlivePingDelay,
        TimeSpan? keepAlivePingTimeout)
    {
        MaxConcurrentConnections = maxConcurrentConnections;
        MaxStreamsPerConnection = maxStreamsPerConnection;
        InitialConnectionWindowSize = initialConnectionWindowSize;
        InitialStreamWindowSize = initialStreamWindowSize;
        MaxReceiveMessageSize = maxReceiveMessageSize;
        KeepAlivePingDelay = keepAlivePingDelay;
        KeepAlivePingTimeout = keepAlivePingTimeout;
    }

    public static DomainResult<TransportLimits> Create(
        int? maxConcurrentConnections = null,
        int? maxStreamsPerConnection = null,
        int? initialConnectionWindowSize = null,
        int? initialStreamWindowSize = null,
        int? maxReceiveMessageSize = null,
        TimeSpan? keepAlivePingDelay = null,
        TimeSpan? keepAlivePingTimeout = null)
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

        return DomainResult<TransportLimits>.Success(new TransportLimits(
            maxConcurrentConnections,
            maxStreamsPerConnection,
            initialConnectionWindowSize,
            initialStreamWindowSize,
            maxReceiveMessageSize,
            keepAlivePingDelay,
            keepAlivePingTimeout));
    }

    private static bool IsSetAndNonPositive(TimeSpan? value) =>
        value.HasValue && value.Value <= TimeSpan.Zero;

    private static DomainResult<TransportLimits> Invalid(string name) =>
        DomainResult<TransportLimits>.Failure(new DomainError(
            RelayHostErrorCodes.ConfigInvalid,
            $"Transport limit '{name}' must be positive when set."));
}
