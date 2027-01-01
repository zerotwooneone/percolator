// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Percolator.Application.Delivery;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Domain.Delivery.Ports;
using Percolator.Desktop.ViewModels;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Desktop.Features.Startup.ViewModels;

/// <summary>
/// Input parameters for configuring the Exchange Manage surface dialog.
/// </summary>
public sealed record ExchangeManageInput(
    ExchangeTileViewModel Exchange,
    IReadOnlyList<PersonaDirectoryEntry> Personas);

/// <summary>
/// Manage surface for an exchange tile: the same persona-link checkbox component as the
/// creation wizard. Checking a persona links it immediately (a vault-local row write);
/// unchecking routes through the "Stop using this Exchange?" confirmation — unlinks are
/// revocations, so they warrant a dialog. Self-hosted exchanges offer the additional
/// local queue-purge option ([INV-DESKTOP-PRESENTATION-MODELS]).
/// </summary>
public partial class ExchangeManageViewModel : ViewModelBase
{
    private readonly IDialogContext<ExchangeManageInput, bool> _dialogContext;
    private readonly IExchangeDirectory _exchanges;
    private readonly IWindowManager _windows;
    private readonly IIdenticonGenerator _identicons;
    private readonly IDialogService _dialogService;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IRelayDeletionWorkflow _relayDeletionWorkflow;
    private readonly IPeerTransportServer _transport;
    private readonly ILogger<ExchangeManageViewModel> _logger;

    private bool _initialized;
    private Guid _relayIdentityId;
    private int _preferredPort;
    private bool _suppressToggle;
    private bool _changed;

    public ExchangeManageViewModel(
        IDialogContext<ExchangeManageInput, bool> dialogContext,
        IExchangeDirectory exchanges,
        IWindowManager windows,
        IIdenticonGenerator identicons,
        IDialogService dialogService,
        IRelayDirectory relayDirectory,
        IRelayDeletionWorkflow relayDeletionWorkflow,
        IPeerTransportServer transport,
        ILogger<ExchangeManageViewModel> logger)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _exchanges = exchanges ?? throw new ArgumentNullException(nameof(exchanges));
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));
        _identicons = identicons ?? throw new ArgumentNullException(nameof(identicons));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _relayDeletionWorkflow = relayDeletionWorkflow ?? throw new ArgumentNullException(nameof(relayDeletionWorkflow));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (dialogContext.Data is not null)
        {
            Initialize(dialogContext.Data.Exchange, dialogContext.Data.Personas);
        }
    }


    /// <summary>Exchange display name shown in the dialog header.</summary>
    public string ExchangeDisplayName { get; private set; } = string.Empty;

    /// <summary>Self-hosted exchanges get the badge, profile accent, and queue-purge option.</summary>
    public bool IsSelfHosted { get; private set; }

    /// <summary>
    /// The single session transport serves every self-hosted exchange — while it is bound,
    /// this exchange is reachable on the wire and cannot be deleted ([DESK-11]).
    /// </summary>
    public bool IsExchangeRunning => IsSelfHosted && _transport.IsRunning;

    /// <summary>Tooltip on the delete affordance while the exchange is live.</summary>
    public string DeleteExchangeTooltip => IsExchangeRunning
        ? "Stop or lock the session before deleting a running Exchange"
        : "Delete this exchange registration";

    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>Persona checkbox rows, pre-checked for personas already linked.</summary>
    public IReadOnlyList<LinkablePersonaModel> Personas { get; private set; } =
        Array.Empty<LinkablePersonaModel>();

    /// <summary>Seeds the surface for the given exchange tile and current persona roster.</summary>
    public void Initialize(
        ExchangeTileViewModel exchange,
        IReadOnlyList<PersonaDirectoryEntry> personas)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        ArgumentNullException.ThrowIfNull(personas);

        _initialized = true;
        _relayIdentityId = exchange.RelayIdentityId;
        _preferredPort = exchange.PreferredPort;
        _changed = false;
        ErrorMessage = null;
        ExchangeDisplayName = exchange.DisplayName;
        IsSelfHosted = exchange.IsSelfHosted;
        OnPropertyChanged(nameof(ExchangeDisplayName));
        OnPropertyChanged(nameof(IsSelfHosted));
        OnPropertyChanged(nameof(IsExchangeRunning));
        OnPropertyChanged(nameof(DeleteExchangeTooltip));
        DeleteExchangeCommand.NotifyCanExecuteChanged();

        var linked = new HashSet<PublicIdentityId>(exchange.LinkedPersonaIds.Select(id => new PublicIdentityId(id)));
        Personas = personas
            .Select(p => new LinkablePersonaModel(
                p.IdentityId,
                p.DisplayName,
                AvatarPresentation.FromIdenticon(_identicons.Generate(p.IdentityId)),
                isLinked: linked.Contains(p.IdentityId),
                notifyChanged: model => TogglePersonaCommand.Execute(model)))
            .ToList();
        OnPropertyChanged(nameof(Personas));
    }

    /// <summary>
    /// Persona checkbox toggle. Checking writes the link immediately; unchecking
    /// displays the confirmation dialog and rolls back if cancelled ([VM-006]).
    /// </summary>
    [RelayCommand]
    private async Task TogglePersonaAsync(LinkablePersonaModel? persona, System.Threading.CancellationToken ct)
    {
        if (persona is null || _suppressToggle)
        {
            return;
        }

        if (persona.IsLinked)
        {
            // HAZ-CROSS-RELAY-IDENTITY-CORRELATION: linking this persona while it is
            // already linked to another relay requires explicit consent.
            var linkedElsewhere = (await _relayDirectory.ListAsync(ct).ConfigureAwait(true))
                .Any(e => e.LinkedOwnerIdentityIds.Contains(persona.PersonaId)
                          && e.RelayIdentityId.Value != _relayIdentityId);
            if (linkedElsewhere)
            {
                var confirm = await _dialogService.ShowAsync(new DialogRequest(
                    "Cross-Relay Identity Correlation",
                    "This persona is already linked to another Relay. Linking the same persona across multiple Relays lets peers or operators across those Relays correlate your PublicIdentityId. Link anyway?",
                    "Link Anyway",
                    "Cancel"), ct, host: _dialogContext.WindowHandle).ConfigureAwait(true);
                if (confirm != DialogResult.Primary)
                {
                    Revert(persona, isLinked: false);
                    return;
                }
            }

            var result = await _exchanges
                .LinkPersonaAsync(new PublicIdentityId(_relayIdentityId), persona.PersonaId, ct)
                .ConfigureAwait(true);
            if (result.IsFailure)
            {
                _logger.LogWarning("Exchange link failed for {PersonaId}: {Error}", persona.PersonaId, result.Error.Description);
                Revert(persona, isLinked: false);
                ErrorMessage = result.Error.Description;
                return;
            }
        }
        else
        {
            var dialogResult = await _windows
                .ShowDialogAsync<StopUsingExchangeDialogViewModel, StopUsingExchangeInput, StopUsingExchangeResult>(
                    new StopUsingExchangeInput(persona.DisplayName, ExchangeDisplayName, IsSelfHosted))
                .ConfigureAwait(true);
            if (dialogResult?.Confirmed != true)
            {
                Revert(persona, isLinked: true);
                return;
            }

            var result = await _relayDeletionWorkflow
                .UnlinkPersonaFromRelayAsync(
                    persona.PersonaId,
                    new PublicIdentityId(_relayIdentityId),
                    purgeOrDeleteMailbox: IsSelfHosted && dialogResult.PurgeQueuedEnvelopes,
                    ct)
                .ConfigureAwait(true);
            if (result.IsFailure)
            {
                _logger.LogWarning("Exchange unlink failed for {PersonaId}: {Error}", persona.PersonaId, result.Error.Description);
                Revert(persona, isLinked: true);
                ErrorMessage = result.Error.Description;
                return;
            }
        }

        ErrorMessage = null;
        _changed = true;
    }

    /// <summary>
    /// [ Edit profile ] — self-hosted only: display name + preferred port through the
    /// persona editor dialog ([VM-014]). Remote exchanges have no editable profile.
    /// </summary>
    [RelayCommand]
    private async Task EditProfileAsync(System.Threading.CancellationToken ct)
    {
        if (!_initialized || !IsSelfHosted)
        {
            return;
        }

        var result = await _windows
            .ShowDialogAsync<CreatePersonaDialogViewModel, PersonaEditorInput, PersonaEditorResult?>(
                PersonaEditorInput.ForEdit(ExchangeDisplayName, _preferredPort, new PublicIdentityId(_relayIdentityId), showPortEditor: true))
            .ConfigureAwait(true);
        if (result is null)
        {
            return;
        }

        var update = await _exchanges
            .UpdateSelfHostedProfileAsync(
                new PublicIdentityId(_relayIdentityId),
                result.DisplayName,
                result.PreferredPort,
                ct)
            .ConfigureAwait(true);
        if (update.IsFailure)
        {
            _logger.LogWarning("Exchange profile edit failed for {RelayId}: {Error}", _relayIdentityId, update.Error.Description);
            ErrorMessage = update.Error.Description;
            return;
        }

        ExchangeDisplayName = result.DisplayName;
        _preferredPort = result.PreferredPort;
        OnPropertyChanged(nameof(ExchangeDisplayName));
        ErrorMessage = null;
        _changed = true;
    }

    /// <summary>
    /// [ Delete Exchange ] — removes the entire exchange registration once no persona is
    /// bound and (for self-hosted) the session transport is not serving it. Two guards:
    /// the button is disabled while running, and the workflow fails on a still-bound
    /// registration ([DESK-11]).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteExchange))]
    private async Task DeleteExchangeAsync(System.Threading.CancellationToken ct)
    {
        if (!CanDeleteExchange())
        {
            return;
        }

        var confirm = await _dialogService.ShowAsync(new DialogRequest(
            "Delete Exchange",
            $"Permanently delete the {ExchangeDisplayName} registration, its relay identity keys, ledger epochs, and pending associations? This cannot be undone.",
            "Delete Exchange",
            "Cancel"), ct).ConfigureAwait(true);
        if (confirm != DialogResult.Primary)
        {
            return;
        }

        var result = IsSelfHosted
            ? await _exchanges
                .DeleteSelfHostedAsync(new PublicIdentityId(_relayIdentityId), ct)
                .ConfigureAwait(true)
            : await _relayDeletionWorkflow
                .DeleteExchangeRegistrationAsync(new PublicIdentityId(_relayIdentityId), ct)
                .ConfigureAwait(true);
        if (result.IsFailure)
        {
            _logger.LogWarning("Delete Exchange failed for {RelayId}: {Error}", _relayIdentityId, result.Error.Description);
            ErrorMessage = result.Error.Description;
            return;
        }

        ErrorMessage = null;
        _dialogContext.Close(true);
    }

    private bool CanDeleteExchange() => _initialized && (IsSelfHosted || !IsExchangeRunning);

    /// <summary>[ Done ] — closes with the changed-flag result.</summary>
    [RelayCommand]
    private void Done()
    {
        _dialogContext.Close(_changed);
    }

    private void Revert(LinkablePersonaModel persona, bool isLinked)
    {
        _suppressToggle = true;
        try
        {
            persona.IsLinked = isLinked;
        }
        finally
        {
            _suppressToggle = false;
        }
    }
}
