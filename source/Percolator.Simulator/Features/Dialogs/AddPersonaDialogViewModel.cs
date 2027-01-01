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
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Topology;

public sealed record RelayOption(string Label, RelayEndpoint? Endpoint, bool IsSelfHosted = false);

public sealed partial class AddPersonaDialogViewModel : ViewModelBase
{
    private readonly IDialogResultContext<SimulatedNodeId> _dialogContext;
    private readonly ISimulatorTopologyStateService _topologyState;

    [ObservableProperty]
    [Required(ErrorMessage = "Name is required.")]
    [MinLength(2, ErrorMessage = "Name must be at least 2 characters.")]
    private string _displayName;

    [ObservableProperty]
    private byte[] _identiconPng;

    public ObservableCollection<RelayOption> AvailableRelays { get; } = new();

    [ObservableProperty]
    private RelayOption? _selectedRelay;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public AddPersonaDialogViewModel(
        IDialogResultContext<SimulatedNodeId> dialogContext,
        ISimulatorTopologyStateService topologyState)
    {
        _dialogContext = dialogContext ?? throw new ArgumentNullException(nameof(dialogContext));
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));

        _displayName = WordPairNameGenerator.Generate();
        var seed = (uint)_displayName.GetHashCode();
        _identiconPng = IdenticonGenerator.CreatePng(seed);

        // Populate available relays
        AvailableRelays.Add(new RelayOption("None (Unlinked — Offline / Zero-Exchange State)", null));
        foreach (var ex in _topologyState.Exchanges)
        {
            AvailableRelays.Add(new RelayOption($"{ex.DisplayName} ({ex.EndpointText})", ex.Endpoint, IsSelfHosted: true));
        }

        // Prefer a non-self-hosted routable relay, then any running exchange, else Unlinked.
        SelectedRelay = AvailableRelays.FirstOrDefault(o => !o.IsSelfHosted && o.Endpoint is not null)
                        ?? AvailableRelays.FirstOrDefault(o => o.Endpoint is not null)
                        ?? AvailableRelays[0];
    }

    partial void OnDisplayNameChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var seed = (uint)value.Trim().GetHashCode();
            IdenticonPng = IdenticonGenerator.CreatePng(seed);
        }
    }

    [RelayCommand]
    public void RandomizeName()
    {
        DisplayName = WordPairNameGenerator.Generate();
        var seed = (uint)DisplayName.GetHashCode();
        IdenticonPng = IdenticonGenerator.CreatePng(seed);
    }

    [RelayCommand]
    public async Task CreateAsync(CancellationToken ct)
    {
        ValidateAllProperties();
        if (HasErrors) return;

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var initialRelay = SelectedRelay?.Endpoint;
            var nodeId = await _topologyState.SpawnPersonaAsync(DisplayName.Trim(), initialRelay, ct);
            _dialogContext.Close(nodeId);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to create persona: {ex.Message}";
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
