// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.Dialogs;

using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Common.Windowing;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Platform;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Topology;

public sealed partial class ShareInvitationDialogViewModel : ViewModelBase
{
    private readonly IDialogContext<SimulatedNodeId, string> _dialogContext;
    private readonly ISimulatorTopologyStateService _topologyState;
    private readonly ISimulatorClipboardService _clipboard;
    private readonly IPersonaNodeFacade _facade;

    public ObservableCollection<RelayOption> AvailableRelays { get; } = new();

    [ObservableProperty]
    private RelayOption? _selectedRelay;

    [ObservableProperty]
    private string _inviteUrl = string.Empty;

    [ObservableProperty]
    private bool _isCopied;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public ShareInvitationDialogViewModel(
        IDialogContext<SimulatedNodeId, string> dialogContext,
        ISimulatorTopologyStateService topologyState,
        ISimulatorClipboardService clipboard)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));

        if (!_topologyState.TryGetPersonaFacade(_dialogContext.Data, out var facade))
        {
            throw new InvalidOperationException($"Persona facade for {_dialogContext.Data} not found.");
        }
        _facade = facade;

        _ = LoadRelaysAndGenerateAsync();
    }

    private async Task LoadRelaysAndGenerateAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var linked = await _facade.GetLinkedExchangesAsync();
            AvailableRelays.Clear();

            foreach (var link in linked)
            {
                AvailableRelays.Add(new RelayOption($"{link.Endpoint.Host}:{link.Endpoint.Port} (Linked)", link.Endpoint));
            }

            // Fallback to active topology relays if no linked exchange yet
            if (AvailableRelays.Count == 0)
            {
                foreach (var ex in _topologyState.Exchanges)
                {
                    AvailableRelays.Add(new RelayOption($"{ex.DisplayName} ({ex.EndpointText})", ex.Endpoint, IsSelfHosted: true));
                }
            }

            SelectedRelay = AvailableRelays.FirstOrDefault(o => !o.IsSelfHosted && o.Endpoint is not null)
                            ?? AvailableRelays.FirstOrDefault(o => o.Endpoint is not null);

            if (SelectedRelay is not null)
            {
                await GenerateInviteAsync();
            }
            else
            {
                ErrorMessage = "No Sovereign Exchanges are currently running. Spawn an Exchange first to generate a routable invitation.";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load exchanges: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnSelectedRelayChanged(RelayOption? value)
    {
        if (value?.Endpoint != null)
        {
            _ = GenerateInviteAsync();
        }
    }

    private async Task GenerateInviteAsync()
    {
        if (SelectedRelay?.Endpoint == null) return;

        IsBusy = true;
        ErrorMessage = null;
        IsCopied = false;
        try
        {
            var result = await _facade.CreateInvitationAsync(SelectedRelay.Endpoint);
            if (result.IsSuccess)
            {
                InviteUrl = result.Value;
            }
            else
            {
                ErrorMessage = result.Error.Description;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to generate invitation: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task CopyAsync()
    {
        if (!string.IsNullOrWhiteSpace(InviteUrl))
        {
            await _clipboard.SetTextAsync(InviteUrl);
            IsCopied = true;
        }
    }

    [RelayCommand]
    public void Done()
    {
        _dialogContext.Close(InviteUrl);
    }

    [RelayCommand]
    public void Cancel()
    {
        _dialogContext.Cancel();
    }
}
