using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Infrastructure.Transport;

using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// <see cref="IRelayPortProbe"/> backed by a bare async TCP connect with a short
/// per-port timeout — a closed or filtered port fails fast so the endpoint scan
/// never stands up a gRPC channel against a port that won't connect.
/// </summary>
public sealed class TcpRelayPortProbe : IRelayPortProbe
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(300);

    public async Task<bool> IsOpenAsync(RelayHost host, int port, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(host);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ConnectTimeout);
            using var client = new TcpClient();
            await client.ConnectAsync(host.Value, port, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Per-port timeout elapsed — treat as closed; caller cancellation flows through.
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
