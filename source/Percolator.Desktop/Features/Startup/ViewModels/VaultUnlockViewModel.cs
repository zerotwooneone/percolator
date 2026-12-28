// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Desktop.Features.Startup.ViewModels;

/// <summary>
/// ViewModel for State 1B (returning-user unlock). Evaluates the candidate passphrase
/// via <see cref="IDatabaseUnlockCoordinator.UnlockAsync"/> and routes the result:
/// master → gate handoff, duress → silent decoy transition, invalid → inline error.
/// </summary>
public partial class VaultUnlockViewModel : ViewModelBase
{
    private readonly IDatabaseUnlockCoordinator _unlockCoordinator;
    private readonly IWindowHandoffCoordinator _handoff;
    private readonly ILogger<VaultUnlockViewModel> _logger;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// Monotonic counter incremented on each failed unlock attempt. The view increments
    /// a subtle shake animation off this notification ([CB-001] animation stays in view).
    /// </summary>
    [ObservableProperty]
    private int _failedAttemptNonce;

    public VaultUnlockViewModel(
        IDatabaseUnlockCoordinator unlockCoordinator,
        IWindowHandoffCoordinator handoff,
        ILogger<VaultUnlockViewModel> logger)
    {
        _unlockCoordinator = unlockCoordinator ?? throw new ArgumentNullException(nameof(unlockCoordinator));
        _handoff = handoff ?? throw new ArgumentNullException(nameof(handoff));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [RelayCommand]
    private Task UnlockAsync(CancellationToken ct) => UnlockCoreAsync(ct, forceGate: false);

    /// <summary>
    /// Shift-override path ([INV-DESKTOP-STEALTH-ACTIVATION-GATE]): bypasses the persona
    /// auto-start preference and always lands on the Identity Gate. Bound declaratively
    /// via Shift+Enter in the view ([VIEW-009]).
    /// </summary>
    [RelayCommand]
    private Task ForceGateUnlockAsync(CancellationToken ct) => UnlockCoreAsync(ct, forceGate: true);

    private async Task UnlockCoreAsync(CancellationToken ct, bool forceGate)
    {
        if (IsBusy)
        {
            return;
        }

        ErrorMessage = null;
        IsBusy = true;

        var candidate = VaultPassphrase.Create(Password);
        try
        {
            UnlockResult result;
            try
            {
                result = await _unlockCoordinator.UnlockAsync(candidate, ct).ConfigureAwait(true);
            }
            catch (Exception)
            {
                // Decoy-vault re-initialization failure (and any other coordinator fault)
                // surfaces as a generic unlock failure — never InvalidCredentials, which
                // would confirm the candidate matched the duress slot.
                ErrorMessage = "The vault could not be unlocked. Please try again.";
                return;
            }

            switch (result)
            {
                case UnlockResult.Success success when !forceGate:
                    await TryAutoStartLaunchAsync(success.Session, ct).ConfigureAwait(true);
                    break;

                case UnlockResult.Success success:
                    await _handoff.TransitionToGateAsync(success.Session, ct).ConfigureAwait(true);
                    break;

                case UnlockResult.DuressActivated duress:
                    // Silent decoy transition: zero error surfacing. The decoy session lets
                    // personas persist into the post-wipe decoy vault — a working vault is
                    // the deniable outcome.
                    await _handoff.TransitionToGateAsync(duress.Session, ct).ConfigureAwait(true);
                    break;

                default:
                    ErrorMessage = "Incorrect password. Please try again.";
                    FailedAttemptNonce++;
                    break;
            }
        }
        finally
        {
            candidate.Zeroize();
            IsBusy = false;
        }
    }

    /// <summary>
    /// Single-persona auto-start bypass: when exactly one persona flagged "Always auto-start
    /// with this persona on unlock", skip straight to the shell. Personas bind no local
    /// port — falls back to the gate when nothing is flagged.
    /// </summary>
    private async Task TryAutoStartLaunchAsync(IAuthenticatedSession session, CancellationToken ct)
    {
        // Post-unlock seam resolution: the persona directory cannot exist in the Stage-1
        // container — it ctor-injects vault repositories from the authenticated session.
        var personas = session.Services.GetRequiredService<IPersonaDirectory>();
        var entries = await personas.ListAsync(ct).ConfigureAwait(true);
        var autoStart = entries.Count(e => e.AutoStart) == 1
            ? entries.First(e => e.AutoStart)
            : null;

        if (autoStart is not null)
        {
            // Personas bind no local port — the auto-start handoff needs only the identity.
            var descriptor = new PersonaLaunchDescriptor(
                autoStart.IdentityId, autoStart.DisplayName);
            var exchangeDescriptors = await ResolvePersistedExchangeLaunchesAsync(session, ct)
                .ConfigureAwait(true);
            if (exchangeDescriptors is null)
            {
                // A persisted exchange could not bind any port — surface the conflict on
                // the gate where the user can deselect/retry instead of silently dropping it.
                await _handoff.TransitionToGateAsync(session, ct).ConfigureAwait(true);
                return;
            }

            await _handoff
                .TransitionToMainShellAsync(session, new[] { descriptor }, exchangeDescriptors, ct: ct)
                .ConfigureAwait(true);
            return;
        }

        await _handoff.TransitionToGateAsync(session, ct).ConfigureAwait(true);
    }

    /// <summary>
    /// Rebuilds the persisted exchange launch selection into leases + descriptors, starting
    /// each endpoint before the session host maps them (first StartAsync wins). Returns
    /// <c>null</c> when a self-hosted exchange cannot acquire any port — the caller falls
    /// back to the Identity Gate so the conflict is visible.
    /// </summary>
    private async Task<IReadOnlyList<ExchangeLaunchDescriptor>?> ResolvePersistedExchangeLaunchesAsync(
        IAuthenticatedSession session,
        CancellationToken ct)
    {
        var settings = session.Services.GetRequiredService<IDesktopSettingsRepository>();
        var raw = await settings
            .GetAppSettingAsync(VaultSettingKeys.SelectedExchangeIds, ct)
            .ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Array.Empty<ExchangeLaunchDescriptor>();
        }

        Guid[] selectedIds;
        try
        {
            selectedIds = JsonSerializer.Deserialize<Guid[]>(raw) ?? Array.Empty<Guid>();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Ignoring corrupt {Key} value; no exchange launch selection restored.", VaultSettingKeys.SelectedExchangeIds);
            return Array.Empty<ExchangeLaunchDescriptor>();
        }

        if (selectedIds.Length == 0)
        {
            return Array.Empty<ExchangeLaunchDescriptor>();
        }

        var exchanges = session.Services.GetRequiredService<IExchangeDirectory>();
        var ports = session.Services.GetRequiredService<IPortReservationService>();
        var selected = new HashSet<Guid>(selectedIds);
        var descriptors = new List<ExchangeLaunchDescriptor>();
        foreach (var entry in (await exchanges.ListAsync(ct).ConfigureAwait(true))
                     .Where(e => e.IsSelfHosted && selected.Contains(e.RelayIdentityId)))
        {
            var lease = await ports.AcquireAsync(entry.PreferredPort, ct).ConfigureAwait(true);
            if (lease is null)
            {
                _logger.LogWarning(
                    "Auto-start exchange {Exchange} cannot bind port {Port}; falling back to the Identity Gate.",
                    entry.DisplayName, entry.PreferredPort);
                DisposeLeases(descriptors);
                return null;
            }

            var descriptor = new ExchangeLaunchDescriptor(
                entry.RelayIdentityId, entry.DisplayName, lease.Port, lease);
            descriptors.Add(descriptor);

            var entity = await settings.GetAsync(entry.RelayIdentityId, ct).ConfigureAwait(true)
                ?? new IdentityLaunchSettings(entry.PreferredPort, entry.PreferredPort, false, 0);
            await settings
                .SaveAsync(entry.RelayIdentityId, entity with { LastBoundPort = lease.Port }, ct)
                .ConfigureAwait(true);

            try
            {
                await exchanges.StartSelfHostedEndpointAsync(descriptor, ct).ConfigureAwait(true);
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
