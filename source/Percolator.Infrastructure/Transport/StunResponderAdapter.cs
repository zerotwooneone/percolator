namespace Percolator.Infrastructure.Transport;

using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Hosting;

/// <summary>
/// Realizes <see cref="IStunResponderPort"/> over the concrete
/// <see cref="UdpStunResponderService"/> so every host — standalone relay, test
/// harness, embedded exchange — drives the same STUN lifecycle contract.
/// </summary>
public sealed class StunResponderAdapter : IStunResponderPort
{
    private readonly UdpStunResponderService _service;

    public StunResponderAdapter(UdpStunResponderService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
    }

    /// <inheritdoc />
    public IPEndPoint? BoundEndpoint => _service.BoundEndpoint;

    public Task StartAsync(CancellationToken ct = default) => _service.StartAsync(ct);

    public Task StopAsync(CancellationToken ct = default) => _service.StopAsync(ct);
}
