// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Startup.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Startup.Models;

public sealed class ExchangeLaunchPlanner : IExchangeLaunchPlanner
{
    private readonly IPersonaDirectory _personas;
    private readonly IExchangeDirectory _exchanges;
    private readonly IPortReservationService _ports;
    private readonly IDesktopSettingsRepository _settings;
    private readonly IExchangeLaunchSelectionStore _selectionStore;
    private readonly ILogger<ExchangeLaunchPlanner> _logger;

    public ExchangeLaunchPlanner(
        IPersonaDirectory personas,
        IExchangeDirectory exchanges,
        IPortReservationService ports,
        IDesktopSettingsRepository settings,
        IExchangeLaunchSelectionStore selectionStore,
        ILogger<ExchangeLaunchPlanner> logger)
    {
        _personas = personas ?? throw new ArgumentNullException(nameof(personas));
        _exchanges = exchanges ?? throw new ArgumentNullException(nameof(exchanges));
        _ports = ports ?? throw new ArgumentNullException(nameof(ports));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _selectionStore = selectionStore ?? throw new ArgumentNullException(nameof(selectionStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<AutoStartLaunchPlan?> ResolveAutoStartAsync(CancellationToken ct = default)
    {
        var entries = await _personas.ListAsync(ct).ConfigureAwait(false);
        var autoStart = entries.Count(e => e.AutoStart) == 1
            ? entries.First(e => e.AutoStart)
            : null;
        if (autoStart is null)
        {
            return null;
        }

        var exchanges = await ResolvePersistedExchangeLaunchesAsync(ct).ConfigureAwait(false);
        return new AutoStartLaunchPlan(
            new PersonaLaunchDescriptor(autoStart.IdentityId, autoStart.DisplayName),
            exchanges);
    }

    /// <summary>
    /// Rebuilds the persisted exchange launch selection into leases + descriptors, starting
    /// each endpoint before the session host maps them (first StartAsync wins). Returns
    /// <c>null</c> when a self-hosted exchange cannot acquire any port.
    /// </summary>
    private async Task<IReadOnlyList<ExchangeLaunchDescriptor>?> ResolvePersistedExchangeLaunchesAsync(
        CancellationToken ct)
    {
        var selected = new HashSet<Guid>(await _selectionStore.LoadAsync(ct).ConfigureAwait(false));
        if (selected.Count == 0)
        {
            return Array.Empty<ExchangeLaunchDescriptor>();
        }

        var descriptors = new List<ExchangeLaunchDescriptor>();
        foreach (var entry in (await _exchanges.ListAsync(ct).ConfigureAwait(false))
                     .Where(e => e.IsSelfHosted && selected.Contains(e.RelayIdentityId)))
        {
            var lease = await _ports.AcquireAsync(entry.PreferredPort, ct).ConfigureAwait(false);
            if (lease is null)
            {
                _logger.LogWarning(
                    "Auto-start exchange {Exchange} cannot bind port {Port}; falling back to the Identity Gate.",
                    entry.DisplayName, entry.PreferredPort);
                DisposeLeases(descriptors);
                return null;
            }

            if (lease.Port != entry.PreferredPort)
            {
                _logger.LogWarning(
                    "Auto-start exchange {Exchange} preferred port {PreferredPort} in use; bound to {BoundPort} instead.",
                    entry.DisplayName, entry.PreferredPort, lease.Port);
            }

            var descriptor = new ExchangeLaunchDescriptor(
                entry.RelayIdentityId, entry.DisplayName, lease.Port, lease);
            descriptors.Add(descriptor);

            var entity = await _settings.GetAsync(entry.RelayIdentityId, ct).ConfigureAwait(false)
                ?? new IdentityLaunchSettings(entry.PreferredPort, entry.PreferredPort, false, 0);
            await _settings
                .SaveAsync(entry.RelayIdentityId, entity with { LastBoundPort = lease.Port }, ct)
                .ConfigureAwait(false);

            try
            {
                await _exchanges.StartSelfHostedEndpointAsync(descriptor, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Non-fatal — the shell surfaces the exchange offline; blocking the
                // auto-start over one endpoint would be worse than a retry next launch.
                _logger.LogError(ex, "Failed to start relay endpoints for {Exchange}.", entry.DisplayName);
            }
        }

        return descriptors;
    }

    private static void DisposeLeases(IEnumerable<ExchangeLaunchDescriptor> descriptors)
    {
        foreach (var descriptor in descriptors)
        {
            descriptor.Lease.Dispose();
        }
    }
}
