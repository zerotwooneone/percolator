namespace Percolator.Infrastructure.DependencyInjection;

using Microsoft.Extensions.Logging;

/// <summary>
/// Clamps chatty framework categories to <see cref="LogLevel.Warning"/> so hot-path
/// request metadata — remote IPs, HTTP/2 connection events, EF Core SQL — never
/// reaches host logs at <see cref="LogLevel.Information"/>.
/// <para>
/// Apply at every builder that owns its own <see cref="ILoggingBuilder"/>: the outer
/// host builder (<c>HostApplicationBuilder.Logging</c>), and the isolated inner
/// <c>WebApplication</c> created inside <c>KestrelPeerTransportServer.StartAsync</c> —
/// the outer clamp does not propagate into the inner app, so
/// <c>KestrelPeerTransportServer</c> re-applies it itself.
/// </para>
/// </summary>
public static class PrivacyClampedLoggingExtensions
{
    public static ILoggingBuilder AddPrivacyClampedLogging(this ILoggingBuilder logging)
    {
        logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        logging.AddFilter("Microsoft.AspNetCore.Hosting", LogLevel.Warning);
        logging.AddFilter("Microsoft.AspNetCore.Server.Kestrel", LogLevel.Warning);
        logging.AddFilter("Grpc", LogLevel.Warning);
        logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
        // Percolator categories can carry account/stream identifiers — clamp them the
        // same way so a host's Information level never emits relay metadata (RH-010).
        logging.AddFilter("Percolator", LogLevel.Warning);
        // Carve-out: the ops summary logger emits only pre-aggregated counters — the
        // relay's sole telemetry surface — so it stays at Information under the clamp.
        logging.AddFilter("Percolator.Relay.Adapters.Hosting.RelayOpsSummaryLogger", LogLevel.Information);
        return logging;
    }
}
