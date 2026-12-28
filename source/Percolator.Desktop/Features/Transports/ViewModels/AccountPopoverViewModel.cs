// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Shell.Services;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Identities;
using R3;

/// <summary>Theme choice shown in the account popover's theme selector.</summary>
public sealed record ThemeOption(AppTheme Theme, string Label);

/// <summary>
/// ViewModel behind the avatar-anchored account flyout: persona summary card,
/// Share My Invitation / Edit Profile / Lock Session, theme selector, and the
/// multi-persona switcher (folded in from the retired rail button). Session-only
/// dependencies — no scoped services ([VM-003]).
/// </summary>
public sealed partial class AccountPopoverViewModel : ViewModelBase
{
    private readonly IThemeService _themeService;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IShareInvitationLauncher _shareInvitationLauncher;
    private readonly IWindowManager _windowManager;
    private readonly IWindowHandoffCoordinator _handoffCoordinator;
    private readonly IShellNavigationStateService _navigationService;
    private readonly IToastService _toastService;
    private readonly ILogger<AccountPopoverViewModel> _logger;
    private CancellationTokenSource? _themeChangeCts;

    public AccountPopoverViewModel(
        IThemeService themeService,
        ICurrentPersonaService currentPersonaService,
        IShareInvitationLauncher shareInvitationLauncher,
        IWindowManager windowManager,
        IWindowHandoffCoordinator handoffCoordinator,
        IShellNavigationStateService navigationService,
        IToastService toastService,
        ILogger<AccountPopoverViewModel> logger)
    {
        _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _shareInvitationLauncher = shareInvitationLauncher ?? throw new ArgumentNullException(nameof(shareInvitationLauncher));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _handoffCoordinator = handoffCoordinator ?? throw new ArgumentNullException(nameof(handoffCoordinator));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        Themes =
        [
            new ThemeOption(AppTheme.Dark, "Dark"),
            new ThemeOption(AppTheme.Light, "Light"),
            new ThemeOption(AppTheme.HighContrast, "High Contrast"),
        ];

        _currentPersona = currentPersonaService.CurrentPersona;
        _activePersonas = currentPersonaService.ActivePersonas;
        _hasMultipleActivePersonas = _activePersonas.Count > 1;
        _selectedTheme = Themes.First(o => o.Theme == _themeService.Current.CurrentValue);

        _themeService.Current
            .Subscribe(theme => SelectedTheme = Themes.First(o => o.Theme == theme))
            .AddTo(ref Bag);

        _currentPersonaService.CurrentPersonaChanged
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(p => CurrentPersona = p)
            .AddTo(ref Bag);

        _currentPersonaService.ActivePersonasChanged
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(ApplyActivePersonasSnapshot)
            .AddTo(ref Bag);
    }

    /// <summary>Selectable themes for the popover ComboBox.</summary>
    public IReadOnlyList<ThemeOption> Themes { get; }

    /// <summary>The persona shown on the popover's summary card.</summary>
    [ObservableProperty]
    private ActivePersonaModel? _currentPersona;

    /// <summary>All launched personas (drives the switch-persona list).</summary>
    [ObservableProperty]
    private IReadOnlyList<ActivePersonaModel> _activePersonas = Array.Empty<ActivePersonaModel>();

    /// <summary>True when the switch-persona section should render (&gt;1 launched persona).</summary>
    [ObservableProperty]
    private bool _hasMultipleActivePersonas;

    /// <summary>Two-way bound theme selector — writes through to <see cref="IThemeService"/>.</summary>
    [ObservableProperty]
    private ThemeOption _selectedTheme;

    /// <summary>True when a valid persona is currently active.</summary>
    public bool HasCurrentPersona => CurrentPersona is { IdentityId.IsValid: true };

    partial void OnSelectedThemeChanged(ThemeOption value)
    {
        if (value is null || value.Theme == _themeService.Current.CurrentValue) return;

        // Latest-wins serialization: a rapid theme flip cancels the in-flight persist
        // so toggles cannot complete out of order.
        _themeChangeCts?.Cancel();
        _themeChangeCts?.Dispose();
        _themeChangeCts = new CancellationTokenSource();
        _ = ApplyThemeSelectionAsync(value.Theme, _themeChangeCts.Token);
    }

    private async Task ApplyThemeSelectionAsync(AppTheme theme, CancellationToken ct)
    {
        try
        {
            var persisted = await _themeService.SetThemeAsync(theme, ct).ConfigureAwait(false);
            if (!persisted)
            {
                _toastService.Show(
                    "Theme applied but could not be saved — it will reset next session",
                    ToastKind.Warning);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer selection.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to apply theme {Theme}", theme);
        }
    }

    private void ApplyActivePersonasSnapshot(IReadOnlyList<ActivePersonaModel> snapshot)
    {
        ActivePersonas = snapshot;
        HasMultipleActivePersonas = snapshot.Count > 1;

        // Persona field updates (profile publish, unread) do not re-fire CurrentPersonaChanged —
        // re-resolve the current persona from the snapshot.
        if (CurrentPersona is { } current)
        {
            var refreshed = snapshot.FirstOrDefault(p => p.IdentityId == current.IdentityId);
            if (refreshed is not null && refreshed != current)
            {
                CurrentPersona = refreshed;
            }
        }
    }

    /// <summary>Launches the Share My Invitation dialog for the active persona.</summary>
    [RelayCommand]
    private Task OpenShareInvitationAsync() => _shareInvitationLauncher.ShowAsync();

    /// <summary>Opens the persona profile editor (display name, bio, avatar).</summary>
    [RelayCommand]
    private void OpenPersonaProfile()
    {
        if (!HasCurrentPersona) return;

        try
        {
            _windowManager.Show<Features.Shell.ViewModels.PersonaProfileDrawerViewModel>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open persona profile editor");
        }
    }

    /// <summary>Secure relock back to the vault gate (Ctrl+Shift+L equivalent).</summary>
    [RelayCommand]
    private Task LockSessionAsync(CancellationToken ct) => _handoffCoordinator.LockSessionAsync(ct);

    /// <summary>
    /// Switches the active persona — the strict No-Quick-Jump rule clears the open
    /// conversation before switching ([NAV-03]).
    /// </summary>
    [RelayCommand]
    private void SwitchPersona(PublicIdentityId personaId)
    {
        if (!personaId.IsValid || personaId == CurrentPersona?.IdentityId) return;

        _navigationService.SelectConversation(null);
        _currentPersonaService.SelectPersonaById(personaId);
    }
}
