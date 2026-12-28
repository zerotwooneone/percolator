// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Percolator.Application.Invitations;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Desktop.Features.Transports.ViewModels;


/// <summary>
/// ViewModel managing the "Share My Invitation" dialog.
/// Encodes local identity metadata, cryptographic routing tokens, and customized port ranges
/// into <c>percolator://invite?...</c> URIs and QR code image bytes.
/// </summary>
public sealed partial class ShareInvitationDialogViewModel : ViewModelBase
{
    private readonly IDialogContext<ShareInvitationDialogParams> _dialogContext;
    private readonly IPeerInvitationCodec _invitationCodec;
    private readonly IClipboardService _clipboardService;
    private readonly IToastService _toastService;
    private readonly IQrCodeGenerator _qrCodeGenerator;
    private readonly ILogger<ShareInvitationDialogViewModel> _logger;

    private readonly PublicIdentityId _identityId;
    private readonly IdentityKey? _identityKey;
    private readonly IReadOnlyDictionary<RelayEndpoint, IdentityKey> _relaySigningKeys;
    private int _invitationPayloadVersion;

    public ShareInvitationDialogViewModel(
        IDialogContext<ShareInvitationDialogParams> dialogContext,
        IPeerInvitationCodec invitationCodec,
        IClipboardService clipboardService,
        IToastService toastService,
        IQrCodeGenerator qrCodeGenerator,
        ILogger<ShareInvitationDialogViewModel> logger)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _invitationCodec = invitationCodec ?? throw new ArgumentNullException(nameof(invitationCodec));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _qrCodeGenerator = qrCodeGenerator ?? throw new ArgumentNullException(nameof(qrCodeGenerator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var p = dialogContext.Data ?? throw new ArgumentNullException(nameof(dialogContext.Data));
        _identityId = p.IdentityId;
        _identityKey = p.IdentityKey;
        AvailableRelays = p.AvailableRelays is { Count: > 0 }
            ? p.AvailableRelays
            : p.RelayEndpoint != null
                ? new[] { p.RelayEndpoint }
                : Array.Empty<RelayEndpoint>();
        _relaySigningKeys = p.RelaySigningKeys;
        _selectedRelayEndpoint = p.RelayEndpoint ?? AvailableRelays.FirstOrDefault();

        _ = RefreshInvitationPayloadAsync();
    }

    public IReadOnlyList<RelayEndpoint> AvailableRelays { get; }

    [ObservableProperty]
    private RelayEndpoint? _selectedRelayEndpoint;

    partial void OnSelectedRelayEndpointChanged(RelayEndpoint? value) => _ = RefreshInvitationPayloadAsync();

    [ObservableProperty]
    private string _invitationUrl = string.Empty;

    [ObservableProperty]
    private byte[]? _qrCodePngBytes;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// Re-encodes the invitation URL and QR code based on the selected relay endpoint.
    /// </summary>
    public async Task RefreshInvitationPayloadAsync()
    {
        var version = ++_invitationPayloadVersion;
        try
        {
            if (_identityKey == null)
            {
                InvitationUrl = string.Empty;
                QrCodePngBytes = null;
                ErrorMessage = "Identity key not found for this persona.";
                return;
            }

            if (SelectedRelayEndpoint == null)
            {
                InvitationUrl = string.Empty;
                QrCodePngBytes = null;
                ErrorMessage = "Add and link a relay first to generate an invitation link.";
                return;
            }

            if (!_relaySigningKeys.TryGetValue(SelectedRelayEndpoint, out var relaySigningKey))
            {
                InvitationUrl = string.Empty;
                QrCodePngBytes = null;
                ErrorMessage = "Relay signing key missing; re-link the relay to generate an invitation.";
                return;
            }

            var payload = new PeerInvitationPayload(
                _identityId,
                _identityKey,
                SelectedRelayEndpoint,
                relaySigningKey);

            var generated = await OffUiThread.RunCpuAsync(() =>
            {
                var url = _invitationCodec.Encode(payload);
                return (url, png: _qrCodeGenerator.GeneratePngBytes(url));
            }).ConfigureAwait(true);
            if (version != _invitationPayloadVersion) return;

            InvitationUrl = generated.url;
            QrCodePngBytes = generated.png;
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to encode peer invitation payload");
            ErrorMessage = "Failed to generate invitation.";
        }
    }

    /// <summary>
    /// Copies the generated invitation URL to the system clipboard.
    /// </summary>
    [RelayCommand]
    public async Task CopyInvitationUrlAsync()
    {
        if (string.IsNullOrWhiteSpace(InvitationUrl)) return;

        try
        {
            await _clipboardService.SetTextAsync(InvitationUrl).ConfigureAwait(true);
            StatusMessage = "Invitation link copied to clipboard!";
            _toastService.Show("Invitation link copied to clipboard", ToastKind.Success);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to copy invitation URL to clipboard");
            ErrorMessage = "Could not copy to clipboard.";
        }
    }

    /// <summary>
    /// Requests dismissal of the dialog window.
    /// </summary>
    [RelayCommand]
    private void Close()
    {
        _dialogContext.Close();
    }
}
