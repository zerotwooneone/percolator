// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Application.Delivery;
using IOutboundConnectionWorkflow = Percolator.Application.Connections.IOutboundConnectionWorkflow;
using AppOutboundStatus = Percolator.Application.Connections.OutboundConnectionStatus;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Domain.Delivery.Ports;
using Percolator.Application.Invitations;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using R3;

namespace Percolator.Desktop.Features.Transports.ViewModels;

public sealed partial class AddConnectionDialogViewModel : ViewModelBase
{
    private readonly IDialogContext<AddConnectionDialogParams, AddConnectionDialogResult> _dialogContext;
    private readonly IPeerInvitationCodec _invitationCodec;
    private readonly IOutboundConnectionWorkflow _outboundWorkflow;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IRelayLinkWorkflow _relayLinkWorkflow;
    private readonly IRelayEndpointScanWorkflow _scanWorkflow;
    private readonly IProfileSyncWorkflow _profileSyncWorkflow;
    private readonly IDialogService _dialogService;
    private readonly IClipboardService _clipboardService;
    private readonly IPersonaDirectory _personaDirectory;
    private readonly IConversationStateService _conversationStateService;
    private readonly IRelayStateService _relayStateService;
    private readonly ILogger<AddConnectionDialogViewModel> _logger;
    private readonly TimeProvider _timeProvider;

    private PublicIdentityId? _activePersonaId;
    private RelayHost? _pendingScanHost;
    private CancellationTokenSource? _scanCts;

    public AddConnectionDialogViewModel(
        IDialogContext<AddConnectionDialogParams, AddConnectionDialogResult> dialogContext,
        IPeerInvitationCodec invitationCodec,
        IOutboundConnectionWorkflow outboundWorkflow,
        IRelayDirectory relayDirectory,
        IRelayLinkWorkflow relayLinkWorkflow,
        IRelayEndpointScanWorkflow scanWorkflow,
        IProfileSyncWorkflow profileSyncWorkflow,
        IDialogService dialogService,
        IClipboardService clipboardService,
        IPersonaDirectory personaDirectory,
        IConversationStateService conversationStateService,
        IRelayStateService relayStateService,
        ILogger<AddConnectionDialogViewModel> logger,
        TimeProvider timeProvider)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _invitationCodec = invitationCodec ?? throw new ArgumentNullException(nameof(invitationCodec));
        _outboundWorkflow = outboundWorkflow ?? throw new ArgumentNullException(nameof(outboundWorkflow));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _relayLinkWorkflow = relayLinkWorkflow ?? throw new ArgumentNullException(nameof(relayLinkWorkflow));
        _scanWorkflow = scanWorkflow ?? throw new ArgumentNullException(nameof(scanWorkflow));
        _profileSyncWorkflow = profileSyncWorkflow ?? throw new ArgumentNullException(nameof(profileSyncWorkflow));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _personaDirectory = personaDirectory ?? throw new ArgumentNullException(nameof(personaDirectory));
        _conversationStateService = conversationStateService ?? throw new ArgumentNullException(nameof(conversationStateService));
        _relayStateService = relayStateService ?? throw new ArgumentNullException(nameof(relayStateService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        _activePersonaId = dialogContext.Data.ActivePersonaId;
        _selectedTabIndex = (int)dialogContext.Data.InitialTab;

        var scanView = _scanCandidates.CreateView(x => x);
        ScanCandidates = SynchronizationContext.Current != null
            ? scanView.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : scanView.ToNotifyCollectionChanged();
        ScanCandidates.AddTo(ref Bag);
        scanView.AddTo(ref Bag);
    }


    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitPeerConnectionCommand))]
    private string _peerInvitationInput = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitRelayConnectionCommand))]
    private string _relayEndpointInput = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitRelayConnectionCommand))]
    private bool _isScanPromptVisible;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitRelayConnectionCommand))]
    private bool _isScanning;

    [ObservableProperty]
    private string _scanPromptText = string.Empty;

    [ObservableProperty]
    private string _scanProgressText = string.Empty;

    private readonly ObservableList<RelayScanCandidateItem> _scanCandidates = new();

    /// <summary>All relays that verified during the scan — the user picks one, then clicks Add Relay.</summary>
    public INotifyCollectionChangedSynchronizedViewList<RelayScanCandidateItem> ScanCandidates { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitRelayConnectionCommand))]
    private bool _isScanResultsVisible;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitRelayConnectionCommand))]
    private RelayScanCandidateItem? _selectedScanCandidate;

    [ObservableProperty]
    private string? _scanResultsText;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitPeerConnectionCommand))]
    private bool _isProbing;

    [ObservableProperty]
    private string _probeStatusText = string.Empty;

    [ObservableProperty]
    private string? _errorMessage;

    public void Initialize(AddConnectionDialogParams parameters)
    {
        _activePersonaId = parameters.ActivePersonaId;
        SelectedTabIndex = (int)parameters.InitialTab;
    }

    partial void OnPeerInvitationInputChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var trimmed = value.Trim();
            if (trimmed != value)
            {
                PeerInvitationInput = trimmed;
            }
        }
    }

    partial void OnSelectedScanCandidateChanged(RelayScanCandidateItem? value)
    {
        if (value is not null)
        {
            RelayEndpointInput = value.Endpoint.HostPort;
        }
    }

    partial void OnRelayEndpointInputChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var trimmed = value.Trim();
            if (trimmed.StartsWith(RelayEndpoint.SchemePrefix, StringComparison.OrdinalIgnoreCase))
            {
                var stripped = trimmed[RelayEndpoint.SchemePrefix.Length..].Trim();
                if (stripped != value)
                {
                    RelayEndpointInput = stripped;
                }
            }
        }
    }

    [RelayCommand]
    private async Task PasteClipboardAsync()
    {
        var text = await _clipboardService.GetTextAsync().ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(text))
        {
            PeerInvitationInput = text.Trim();
        }
    }

    private bool CanSubmitPeerConnection() =>
        !IsProbing && _invitationCodec.Decode(PeerInvitationInput).IsSuccess;

    [RelayCommand(CanExecute = nameof(CanSubmitPeerConnection))]
    private async Task SubmitPeerConnectionAsync()
    {
        ErrorMessage = null;
        if (string.IsNullOrWhiteSpace(PeerInvitationInput))
        {
            ErrorMessage = "Please enter a peer invitation.";
            return;
        }

        var decodeResult = _invitationCodec.Decode(PeerInvitationInput);
        if (decodeResult.IsFailure)
        {
            ErrorMessage = decodeResult.Error.Description;
            return;
        }

        if (_activePersonaId == null || !_activePersonaId.Value.IsValid)
        {
            ErrorMessage = "No active persona selected.";
            return;
        }

        var payload = decodeResult.Value!;
        IsProbing = true;
        ProbeStatusText = "Probing network route...";

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30), _timeProvider);

            // Peer on an unlinked relay: offer to join it first. The link workflow
            // verifies the relay's proved signing key against the invitation BEFORE
            // any mailbox registration / pre-key upload (fails closed on mismatch).
            var directoryEntries = await _relayDirectory.ListAsync(cts.Token).ConfigureAwait(true);
            var alreadyLinked = directoryEntries.Any(e =>
                e.RelayIdentityId == payload.RelayIdentityId &&
                e.LinkedOwnerIdentityIds.Contains(_activePersonaId.Value));
            if (!alreadyLinked)
            {
                var confirm = await _dialogService.ShowAsync(new DialogRequest(
                    "Join Relay to Reach Peer?",
                    $"This peer is reachable on '{payload.RelayEndpoint.Value}', a Relay your persona has not linked. Linking lets that Relay's operator correlate your PublicIdentityId with other Relays you use. Link this Relay and connect?",
                    "Link && Connect",
                    "Cancel"), cts.Token, host: _dialogContext.WindowHandle).ConfigureAwait(true);
                if (confirm != DialogResult.Primary)
                {
                    return;
                }

                ProbeStatusText = "Linking persona to the peer's relay...";
                var linkResult = await OffUiThread.RunAsync(t =>
                    _relayLinkWorkflow.LinkAndBootstrapRemoteRelayAsync(
                        _activePersonaId.Value,
                        DeviceId.Primary,
                        payload.RelayEndpoint,
                        initialOneTimePreKeyCount: 20u,
                        expectedRelaySigningKey: payload.RelaySigningPublicKey,
                        ct: t),
                    cts.Token)
                    .ConfigureAwait(true);
                if (linkResult.IsFailure)
                {
                    _logger.LogWarning("Join-relay bootstrap failed for {Endpoint}: {Error}",
                        payload.RelayEndpoint, linkResult.Error.Description);
                    ErrorMessage = linkResult.Error.Description;
                    return;
                }

                // Refresh the Left Rail so the newly linked relay renders immediately.
                await _relayStateService.LoadRelaysForPersonaAsync(_activePersonaId.Value, cts.Token)
                    .ConfigureAwait(true);
                ProbeStatusText = "Probing network route...";
            }

            var workflowResult = await OffUiThread.RunAsync(t =>
                _outboundWorkflow.ConnectAsync(
                    _activePersonaId.Value,
                    payload,
                    TimeSpan.FromSeconds(3), t)).ConfigureAwait(true);

            if (workflowResult.IsFailure)
            {
                ErrorMessage = workflowResult.Error.Description;
                return;
            }

            var peerDisplayName = $"Peer {payload.IdentityId.Value:N}"[..12];

            OutboundConnectionStatus dialogStatus;
            if (workflowResult.Value!.Status == AppOutboundStatus.Connected)
            {
                dialogStatus = OutboundConnectionStatus.Connected;
            }
            else
            {
                dialogStatus = OutboundConnectionStatus.PendingOffline;
                var pendingModel = new OutboundPendingConnectionModel(
                    _activePersonaId.Value,
                    payload.IdentityId,
                    peerDisplayName,
                    payload,
                    payload.RelayIdentityId,
                    _timeProvider.GetUtcNow());
                _conversationStateService.StagePendingOutbound(pendingModel);
            }

            CloseWithResult(new AddConnectionDialogResult(
                dialogStatus,
                Invitation: payload,
                PeerId: payload.IdentityId));
        }
        finally
        {
            IsProbing = false;
            ProbeStatusText = string.Empty;
        }
    }

    private bool CanSubmitRelayConnection() =>
        !IsProbing && !IsScanning && !IsScanPromptVisible && IsRelayInputRecognized(RelayEndpointInput)
        && (!IsScanResultsVisible || HasExplicitPort(RelayEndpointInput));

    /// <summary>
    /// While scan results are showing, submission requires a port in the input —
    /// otherwise a bare host would resubmit and loop back into the scan prompt.
    /// </summary>
    private static bool HasExplicitPort(string? input) =>
        RelayEndpoint.Create(StripEndpointScheme(input)) is { IsSuccess: true } r && r.Value!.Port.HasValue;

    private static string StripEndpointScheme(string? input)
    {
        var clean = (input ?? string.Empty).Trim();
        if (clean.StartsWith(RelayEndpoint.SchemePrefix, StringComparison.OrdinalIgnoreCase))
        {
            clean = clean[RelayEndpoint.SchemePrefix.Length..].Trim();
        }

        return clean.TrimEnd('/');
    }

    private static bool IsRelayInputRecognized(string? input)
    {
        var clean = StripEndpointScheme(input);
        if (clean.Length == 0)
        {
            return false;
        }

        return RelayEndpoint.Create(clean).IsSuccess || RelayHost.Create(clean).IsSuccess;
    }

    /// <summary>Dismisses the scan prompt without scanning — the user enters a port by hand.</summary>
    [RelayCommand]
    private void EnterPortManually()
    {
        IsScanPromptVisible = false;
        _pendingScanHost = null;
    }

    [RelayCommand]
    private void CancelScan() => _scanCts?.Cancel();

    /// <summary>Consent-gated canonical-port scan — runs only after the user confirms the prompt.</summary>
    [RelayCommand]
    private async Task ConfirmScanAsync()
    {
        if (_pendingScanHost is null || IsScanning)
        {
            IsScanPromptVisible = false;
            return;
        }

        var host = _pendingScanHost;
        IsScanPromptVisible = false;
        IsScanning = true;
        ErrorMessage = null;
        _scanCandidates.Clear();
        SelectedScanCandidate = null;
        ScanResultsText = null;
        IsScanResultsVisible = false;
        ScanProgressText = $"Probing {host}…";
        _scanCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<RelayScanProgress>(p =>
                ScanProgressText = p.VerifiedPort.HasValue
                    ? $"Verified relay on port {p.VerifiedPort}"
                    : $"Probing {host} — {p.PortsProbed}/{p.PortsTotal} ports"
                        + (p.OpenPort.HasValue ? $" — open port {p.OpenPort}" : string.Empty));

            var result = await OffUiThread.RunAsync(
                    t => _scanWorkflow.ScanAsync(host, PortRange.DefaultDynamicRange, progress, t),
                    _scanCts.Token)
                .ConfigureAwait(true);

            if (result.IsSuccess)
            {
                // Every verified port is a candidate — the user picks one and clicks
                // Add Relay; the scan never submits on their behalf.
                foreach (var candidate in result.Value!)
                {
                    _scanCandidates.Add(new RelayScanCandidateItem(candidate.Endpoint, candidate.RelayIdentityId));
                }

                ScanResultsText = _scanCandidates.Count == 1
                    ? $"Found 1 relay on {host} — confirm, then Add Relay:"
                    : $"Found {_scanCandidates.Count} relays on {host} — pick one, then Add Relay:";
                IsScanResultsVisible = true;
                if (_scanCandidates.Count == 1)
                {
                    SelectedScanCandidate = _scanCandidates[0];
                }

                return;
            }

            ErrorMessage = result.Error.Description;
        }
        catch (OperationCanceledException)
        {
            ScanProgressText = "Scan cancelled.";
        }
        finally
        {
            IsScanning = false;
            _scanCts?.Dispose();
            _scanCts = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSubmitRelayConnection))]
    private async Task SubmitRelayConnectionAsync()
    {
        ErrorMessage = null;
        var clean = StripEndpointScheme(RelayEndpointInput);
        if (clean.Length == 0)
        {
            ErrorMessage = "Please enter a relay endpoint (host:port).";
            return;
        }

        if (clean.StartsWith("relay://", StringComparison.OrdinalIgnoreCase) ||
            clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = "Invalid relay endpoint format. Expected percolator://host:port or host:port (e.g. 127.0.0.1:5100).";
            return;
        }

        var endpointResult = RelayEndpoint.Create(clean);
        if (endpointResult.IsFailure || !endpointResult.Value!.Port.HasValue)
        {
            // Portless input — a bare host gets the consent-gated scan prompt.
            var hostCandidate = endpointResult.IsSuccess ? endpointResult.Value!.Host : clean;
            if (RelayHost.Create(hostCandidate) is { IsSuccess: true } hostResult)
            {
                _pendingScanHost = hostResult.Value;
                ScanPromptText = $"No port specified — scan {hostResult.Value} for a relay on ports {PortRange.DefaultDynamicRange.MinPort}–{PortRange.DefaultDynamicRange.MaxPort}?";
                IsScanResultsVisible = false;
                IsScanPromptVisible = true;
                return;
            }

            ErrorMessage = "Invalid relay endpoint format. Expected percolator://host:port or host:port (e.g. 127.0.0.1:5100).";
            return;
        }

        var host = endpointResult.Value!.Host;
        var port = endpointResult.Value.Port!.Value;

        PublicIdentityId activePersonaId;
        if (_activePersonaId.HasValue && _activePersonaId.Value.IsValid)
        {
            activePersonaId = _activePersonaId.Value;
        }
        else
        {
            var personas = await _personaDirectory.ListAsync().ConfigureAwait(true);
            if (personas.Count == 0)
            {
                ErrorMessage = "No active persona found. Please select a persona first.";
                return;
            }

            activePersonaId = personas[0].IdentityId;
        }

        IsProbing = true;
        ProbeStatusText = "Connecting to relay...";

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30), _timeProvider);
            var relayEndpoint = RelayEndpoint.FromHostAndPort(host, port);

            // HAZ-CROSS-RELAY-IDENTITY-CORRELATION: warn before linking this persona to
            // an additional relay — peers/operators across relays could correlate the
            // same PublicIdentityId.
            var existingRelays = await _relayDirectory.ListAsync(cts.Token).ConfigureAwait(true);
            if (existingRelays.Any(e => e.LinkedOwnerIdentityIds.Contains(activePersonaId) && !e.Endpoint.Equals(relayEndpoint)))
            {
                var confirm = await _dialogService.ShowAsync(new DialogRequest(
                    "Cross-Relay Identity Correlation",
                    "This persona is already linked to another Relay. Linking the same persona across multiple Relays lets peers or operators across those Relays correlate your PublicIdentityId. Link anyway?",
                    "Link Anyway",
                    "Cancel"), cts.Token, host: _dialogContext.WindowHandle).ConfigureAwait(true);
                if (confirm != DialogResult.Primary)
                {
                    return;
                }
            }

            ProbeStatusText = "Linking persona and bootstrapping relay...";
            var linkResult = await OffUiThread.RunAsync(t =>
                _relayLinkWorkflow.LinkAndBootstrapRemoteRelayAsync(
                    activePersonaId,
                    DeviceId.Primary,
                    relayEndpoint,
                    initialOneTimePreKeyCount: 20u,
                    ct: t),
                cts.Token)
                .ConfigureAwait(true);

            if (linkResult.IsFailure)
            {
                _logger.LogWarning("Relay link bootstrap failed for {Endpoint}: {Error}",
                    relayEndpoint, linkResult.Error.Description);
                ErrorMessage = linkResult.Error.Description;
                return;
            }

            // Relayed-profile activation: republish the persona profile so the new
            // mailbox serves it (no revision advance — metadata only changed lanes).
            var personas = await _personaDirectory.ListAsync(cts.Token).ConfigureAwait(true);
            var displayName = personas.FirstOrDefault(p => p.IdentityId == activePersonaId)?.DisplayName ?? "User";
            var publishResult = await _profileSyncWorkflow
                .PublishOwnProfileAsync(
                    new PublishOwnProfileCommand(activePersonaId, displayName, AdvanceRevision: false),
                    cts.Token)
                .ConfigureAwait(true);
            if (publishResult.IsFailure)
            {
                _logger.LogWarning("Profile publish after relay link failed for persona {PersonaId}: {Error}",
                    activePersonaId, publishResult.Error.Description);
            }

            CloseWithResult(new AddConnectionDialogResult(
                OutboundConnectionStatus.RelayAdded,
                RelayEndpoint: relayEndpoint.ToString()));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect and add relay {Host}:{Port}", host, port);
            ErrorMessage = $"Failed to add relay: {ex.Message}";
        }
        finally
        {
            IsProbing = false;
            ProbeStatusText = string.Empty;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        CloseWithResult(new AddConnectionDialogResult(OutboundConnectionStatus.Cancelled));
    }

    private void CloseWithResult(AddConnectionDialogResult result)
    {
        _dialogContext.Close(result);
    }
}
