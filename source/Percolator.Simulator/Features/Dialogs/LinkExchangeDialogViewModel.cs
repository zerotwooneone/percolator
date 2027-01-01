// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.Dialogs;

using System;
using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Common.Windowing;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Topology;

public sealed partial class LinkExchangeDialogViewModel : ViewModelBase
{
    private readonly IDialogContext<SimulatedNodeId, RelayEndpoint> _dialogContext;
    private readonly ISimulatorTopologyStateService _topologyState;
    private readonly IPersonaNodeFacade _facade;

    public ObservableCollection<RelayOption> AvailableRelays { get; } = new();

    [ObservableProperty]
    private RelayOption? _selectedRelay;

    [ObservableProperty]
    private bool _isExistingRelay = true;

    [ObservableProperty]
    private bool _isCustomRelay;

    [ObservableProperty]
    private string _customHost = "127.0.0.1";

    [ObservableProperty]
    [Range(1024, 65535, ErrorMessage = "Port must be between 1024 and 65535.")]
    private int _customPort = 5100;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public LinkExchangeDialogViewModel(
        IDialogContext<SimulatedNodeId, RelayEndpoint> dialogContext,
        ISimulatorTopologyStateService topologyState)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));

        if (!_topologyState.TryGetPersonaFacade(_dialogContext.Data, out var facade))
        {
            throw new InvalidOperationException($"Persona facade for {_dialogContext.Data} not found.");
        }
        _facade = facade;

        foreach (var ex in _topologyState.Exchanges)
        {
            AvailableRelays.Add(new RelayOption($"{ex.DisplayName} ({ex.EndpointText})", ex.Endpoint, IsSelfHosted: true));
        }

        SelectedRelay = AvailableRelays.FirstOrDefault(o => !o.IsSelfHosted && o.Endpoint is not null)
                        ?? AvailableRelays.FirstOrDefault(o => o.Endpoint is not null);

        if (SelectedRelay is null)
        {
            IsExistingRelay = false;
            IsCustomRelay = true;
        }
    }

    partial void OnIsExistingRelayChanged(bool value)
    {
        if (value && IsCustomRelay) IsCustomRelay = false;
    }

    partial void OnIsCustomRelayChanged(bool value)
    {
        if (value && IsExistingRelay) IsExistingRelay = false;
    }

    [RelayCommand]
    public async Task LinkAsync(CancellationToken ct)
    {
        RelayEndpoint? targetEndpoint = null;
        if (IsExistingRelay)
        {
            targetEndpoint = SelectedRelay?.Endpoint;
            if (targetEndpoint == null)
            {
                ErrorMessage = "Please select an active Sovereign Exchange.";
                return;
            }
        }
        else
        {
            ValidateAllProperties();
            if (HasErrors) return;

            try
            {
                targetEndpoint = RelayEndpoint.FromHostAndPort(CustomHost.Trim(), CustomPort);
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Invalid endpoint: {ex.Message}";
                return;
            }
        }

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var result = await _facade.LinkExchangeAsync(targetEndpoint, ct);
            if (result.IsSuccess)
            {
                _dialogContext.Close(targetEndpoint);
            }
            else
            {
                ErrorMessage = $"Failed to link exchange: {result.Error.Description}";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error linking exchange: {ex.Message}";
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
