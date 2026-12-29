namespace Percolator.Application.Hosting;

using System.Net;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Lifecycle port over the STUN binding responder (<c>UdpStunResponderService</c>).
/// The concrete adapter lives in <c>Percolator.Infrastructure</c> so every host —
/// standalone relay, test harness, embedded exchange — realizes the same port.
/// </summary>
public interface IStunResponderPort
{
    Task StartAsync(CancellationToken ct = default);

    Task StopAsync(CancellationToken ct = default);

    /// <summary>The bound UDP endpoint, or null until the listener is up.</summary>
    IPEndPoint? BoundEndpoint { get; }
}
