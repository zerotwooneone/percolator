// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.Dialogs;

using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Application.Invitations;
using Percolator.Common.Windowing;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Topology;

public sealed partial class ConnectToPeerDialogViewModel : ViewModelBase
{
    private readonly IDialogContext<SimulatedNodeId, bool> _dialogContext;
    private readonly ISimulatorTopologyStateService _topologyState;
    private readonly IPeerInvitationCodec _invitationCodec;
    private readonly IPersonaNodeFacade _facade;

    [ObservableProperty]
    [Required(ErrorMessage = "Invitation URI is required.")]
    private string _inviteUri = string.Empty;

    [ObservableProperty]
    private string _peerPreviewText = "Paste a valid percolator://invite/... URI above to preview peer details.";

    [ObservableProperty]
    private bool _canConnect;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public ConnectToPeerDialogViewModel(
        IDialogContext<SimulatedNodeId, bool> dialogContext,
        ISimulatorTopologyStateService topologyState,
        IPeerInvitationCodec invitationCodec)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));
        _invitationCodec = invitationCodec ?? throw new ArgumentNullException(nameof(invitationCodec));

        if (!_topologyState.TryGetPersonaFacade(_dialogContext.Data, out var facade))
        {
            throw new InvalidOperationException($"Persona facade for {_dialogContext.Data} not found.");
        }
        _facade = facade;
    }

    partial void OnInviteUriChanged(string value)
    {
        ErrorMessage = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            PeerPreviewText = "Paste a valid percolator://invite/... URI above to preview peer details.";
            CanConnect = false;
            return;
        }

        var trimmed = value.Trim();
        var decode = _invitationCodec.Decode(trimmed);
        if (decode.IsSuccess)
        {
            var p = decode.Value;
            var keyHex = Convert.ToHexString(p.IdentityKey.Span);
            PeerPreviewText = $"Peer Public ID: {p.IdentityId}\nIdentity Key: {keyHex[..16]}...{keyHex[^8..]}\nExchange Endpoint: {p.RelayEndpoint}\nBlinded Routing Token: {Convert.ToHexString(p.RoutingToken.ToByteArray())}";
            CanConnect = true;
        }
        else
        {
            PeerPreviewText = $"Invalid Invitation URI: {decode.Error.Description}";
            CanConnect = false;
        }
    }

    [RelayCommand]
    public async Task ConnectAsync(CancellationToken ct)
    {
        if (!CanConnect || string.IsNullOrWhiteSpace(InviteUri)) return;

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var result = await _facade.ConnectWithInvitationAsync(InviteUri.Trim(), ct);
            if (result.IsSuccess)
            {
                _dialogContext.Close(true);
            }
            else
            {
                ErrorMessage = $"Failed to connect: {result.Error.Description}";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error initiating connection: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _dialogContext.Cancel();
    }
}
