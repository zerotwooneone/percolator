using Microsoft.Extensions.Logging;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Delivery;

/// <summary>
/// Two-phase scan: Phase A TCP-probes the whole range (canonical
/// <see cref="PortRange.MinPort"/> first, remaining ports throttled to 16 concurrent
/// connects); Phase B runs the gRPC PoP identity probe on each open port in ascending
/// order and collects every verified relay as a candidate for the caller to present.
/// </summary>
public sealed class RelayEndpointScanWorkflow : IRelayEndpointScanWorkflow
{
    private const int MaxConcurrentProbes = 16;

    private readonly IRelayPortProbe _portProbe;
    private readonly IRelayMailboxProvisioner _mailboxProvisioner;
    private readonly ILogger<RelayEndpointScanWorkflow> _logger;

    public RelayEndpointScanWorkflow(
        IRelayPortProbe portProbe,
        IRelayMailboxProvisioner mailboxProvisioner,
        ILogger<RelayEndpointScanWorkflow> logger)
    {
        _portProbe = portProbe ?? throw new ArgumentNullException(nameof(portProbe));
        _mailboxProvisioner = mailboxProvisioner ?? throw new ArgumentNullException(nameof(mailboxProvisioner));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DomainResult<IReadOnlyList<RelayScanCandidate>>> ScanAsync(
        RelayHost host,
        PortRange range,
        IProgress<RelayScanProgress>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(range);

        var total = range.MaxPort - range.MinPort + 1;
        var probed = 0;
        int? lastOpen = null;
        int? lastVerified = null;
        var openPorts = new List<int>();
        var gate = new object();

        void Report()
        {
            progress?.Report(new RelayScanProgress(probed, total, lastOpen, lastVerified));
        }

        async Task ProbePortAsync(int port)
        {
            bool isOpen;
            try
            {
                isOpen = await _portProbe.IsOpenAsync(host, port, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // A faulting probe (DNS, refused connect raced a close, etc.) must not
                // abort the sweep — treat the port as closed, but keep it observable:
                // a DNS-error storm across the whole range was previously invisible.
                _logger.LogDebug(ex, "Port probe faulted for {Host}:{Port}; treating as closed", host.Value, port);
                isOpen = false;
            }

            lock (gate)
            {
                probed++;
                if (isOpen)
                {
                    openPorts.Add(port);
                    lastOpen = port;
                }

                Report();
            }
        }

        // Phase A — canonical port first so its result reports early; the rest of the
        // range is swept throttled in parallel. Nothing short-circuits on the canonical hit.
        ct.ThrowIfCancellationRequested();
        await ProbePortAsync(range.MinPort).ConfigureAwait(false);

        using var throttle = new SemaphoreSlim(MaxConcurrentProbes);
        var pending = new List<Task>();
        for (var port = range.MinPort + 1; port <= range.MaxPort; port++)
        {
            await throttle.WaitAsync(ct).ConfigureAwait(false);
            var candidate = port;
            pending.Add(Task.Run(async () =>
            {
                try
                {
                    await ProbePortAsync(candidate).ConfigureAwait(false);
                }
                finally
                {
                    throttle.Release();
                }
            }));
        }

        await Task.WhenAll(pending).ConfigureAwait(false);

        // Phase B — PoP verification on open ports only, ascending. Every verified
        // port becomes a candidate; picking is the caller's (user's) job, not the scan's.
        var candidates = new List<RelayScanCandidate>();
        foreach (var port in openPorts.OrderBy(p => p))
        {
            ct.ThrowIfCancellationRequested();
            var endpoint = RelayEndpoint.FromHostAndPort(host.Value, port);
            var probeResult = await _mailboxProvisioner
                .ProbeRelayIdentityAsync(endpoint, ct)
                .ConfigureAwait(false);
            if (probeResult.IsSuccess && probeResult.Value is { } signingKey)
            {
                lock (gate)
                {
                    lastVerified = port;
                    Report();
                }

                candidates.Add(new RelayScanCandidate(
                    endpoint,
                    RelayRegistration.DeriveRelayIdentityId(signingKey)));
            }
        }

        if (candidates.Count > 0)
        {
            return DomainResult<IReadOnlyList<RelayScanCandidate>>.Success(candidates);
        }

        return DomainResult<IReadOnlyList<RelayScanCandidate>>.Failure(new DomainError(
            "NO_RELAY_FOUND",
            $"No Percolator relay found on {host} ports {range.MinPort}-{range.MaxPort}."));
    }
}
