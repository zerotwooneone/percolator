// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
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
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Desktop.Features.Transports.ViewModels;

public sealed partial class AddConnectionDialogViewModel : ViewModelBase
{
    private readonly IDialogContext<PublicIdentityId, AddConnectionDialogResult> _dialogContext;
    private readonly IPeerInvitationCodec _invitationCodec;
    private readonly IOutboundConnectionWorkflow _outboundWorkflow;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IRelayLinkWorkflow _relayLinkWorkflow;
    private readonly IProfileSyncWorkflow _profileSyncWorkflow;
    private readonly IDialogService _dialogService;
    private readonly IClipboardService _clipboardService;
    private readonly IPersonaDirectory _personaDirectory;
    private readonly IConversationStateService _conversationStateService;
    private readonly ILogger<AddConnectionDialogViewModel> _logger;
    private readonly TimeProvider _timeProvider;

    private PublicIdentityId? _activePersonaId;

    public AddConnectionDialogViewModel(
        IDialogContext<PublicIdentityId, AddConnectionDialogResult> dialogContext,
        IPeerInvitationCodec invitationCodec,
        IOutboundConnectionWorkflow outboundWorkflow,
        IRelayDirectory relayDirectory,
        IRelayLinkWorkflow relayLinkWorkflow,
        IProfileSyncWorkflow profileSyncWorkflow,
        IDialogService dialogService,
        IClipboardService clipboardService,
        IPersonaDirectory personaDirectory,
        IConversationStateService conversationStateService,
        ILogger<AddConnectionDialogViewModel> logger,
        TimeProvider timeProvider)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _invitationCodec = invitationCodec ?? throw new ArgumentNullException(nameof(invitationCodec));
        _outboundWorkflow = outboundWorkflow ?? throw new ArgumentNullException(nameof(outboundWorkflow));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _relayLinkWorkflow = relayLinkWorkflow ?? throw new ArgumentNullException(nameof(relayLinkWorkflow));
        _profileSyncWorkflow = profileSyncWorkflow ?? throw new ArgumentNullException(nameof(profileSyncWorkflow));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _personaDirectory = personaDirectory ?? throw new ArgumentNullException(nameof(personaDirectory));
        _conversationStateService = conversationStateService ?? throw new ArgumentNullException(nameof(conversationStateService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        _activePersonaId = dialogContext.Data;
    }


    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitPeerConnectionCommand))]
    private string _peerInvitationInput = string.Empty;

    [ObservableProperty]
    private string _relayEndpointInput = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitPeerConnectionCommand))]
    private bool _isProbing;

    [ObservableProperty]
    private string _probeStatusText = string.Empty;

    [ObservableProperty]
    private string? _errorMessage;

    public void Initialize(PublicIdentityId activePersonaId)
    {
        _activePersonaId = activePersonaId;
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

    partial void OnRelayEndpointInputChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var trimmed = value.Trim();
            if (trimmed.StartsWith("percolator://", StringComparison.OrdinalIgnoreCase))
            {
                var stripped = trimmed["percolator://".Length..].Trim();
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

    [RelayCommand]
    private async Task SubmitRelayConnectionAsync()
    {
        ErrorMessage = null;
        if (string.IsNullOrWhiteSpace(RelayEndpointInput))
        {
            ErrorMessage = "Please enter a relay endpoint (host:port).";
            return;
        }

        var clean = RelayEndpointInput.Trim();
        if (clean.StartsWith("relay://", StringComparison.OrdinalIgnoreCase) ||
            clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = "Invalid relay endpoint format. Expected percolator://host:port or host:port (e.g. 127.0.0.1:5100).";
            return;
        }

        if (clean.StartsWith("percolator://", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean["percolator://".Length..];
        }

        clean = clean.TrimEnd('/');
        var colonIndex = clean.LastIndexOf(':');
        if (colonIndex <= 0 || !int.TryParse(clean[(colonIndex + 1)..], out var port) || port < 1 || port > 65535)
        {
            ErrorMessage = "Invalid relay endpoint format. Expected percolator://host:port or host:port (e.g. 127.0.0.1:5100).";
            return;
        }

        var host = clean[..colonIndex].Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            ErrorMessage = "Invalid host specified for relay endpoint.";
            return;
        }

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
                    "Cancel"), cts.Token).ConfigureAwait(true);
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
                    t),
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
