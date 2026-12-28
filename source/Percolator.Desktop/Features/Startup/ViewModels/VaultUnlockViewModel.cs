// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Windowing;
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
        IWindowHandoffCoordinator handoff)
    {
        _unlockCoordinator = unlockCoordinator ?? throw new ArgumentNullException(nameof(unlockCoordinator));
        _handoff = handoff ?? throw new ArgumentNullException(nameof(handoff));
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
        // Session-collaborator resolution stays at the handoff coordinator's composition
        // seam — this VM is Stage-1-rooted and never touches session.Services itself.
        var plan = await _handoff.ResolveAutoStartLaunchAsync(session, ct).ConfigureAwait(true);
        if (plan?.Exchanges is not { } exchanges)
        {
            // Either no persona is flagged for auto-start, or a persisted exchange could not
            // bind any port — the conflict surfaces on the gate where the user can
            // deselect/retry instead of silently dropping the exchange.
            await _handoff.TransitionToGateAsync(session, ct).ConfigureAwait(true);
            return;
        }

        await _handoff
            .TransitionToMainShellAsync(session, new[] { plan.Persona }, exchanges, ct: ct)
            .ConfigureAwait(true);
    }
}
