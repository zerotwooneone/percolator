// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.PersonaInspector;

using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Common.Windowing;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Simulator.Features.Dialogs;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.Topology;
using R3;

public sealed partial class PersonaExchangesTabViewModel : ViewModelBase
{
    private readonly IPersonaNodeFacade _facade;
    private readonly IWindowManager _windowManager;

    public ObservableCollection<LinkedExchangeReadModel> Exchanges { get; } = new();

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isBusy;

    public PersonaExchangesTabViewModel(
        IPersonaNodeFacade facade,
        IWindowManager windowManager)
    {
        _facade = facade ?? throw new ArgumentNullException(nameof(facade));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));

        _facade.Events
            .Where(evt => evt is PersonaExchangeBindingChangedEvent)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(evt =>
            {
                _ = RefreshExchangesAsync();
            })
            .AddTo(ref Bag);

        _ = RefreshExchangesAsync();
    }

    [RelayCommand]
    public async Task RefreshExchangesAsync()
    {
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var list = await _facade.GetLinkedExchangesAsync();
            Exchanges.Clear();
            foreach (var ex in list)
            {
                Exchanges.Add(ex);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to read linked exchanges: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task OpenLinkExchangeDialogAsync()
    {
        var result = await _windowManager.ShowDialogAsync<LinkExchangeDialogViewModel, SimulatedNodeId, RelayEndpoint>(_facade.NodeId);
        if (result != null)
        {
            await RefreshExchangesAsync();
        }
    }

    [RelayCommand]
    public async Task ForceReDrainAsync(LinkedExchangeReadModel exchange, CancellationToken ct)
    {
        if (exchange == null) return;
        ErrorMessage = null;
        try
        {
            var result = await _facade.ForceReDrainAsync(exchange.Endpoint, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Force re-drain failed: {result.Error.Description}";
            }
            else
            {
                await RefreshExchangesAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Force re-drain error: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task UnlinkAsync(LinkedExchangeReadModel exchange, CancellationToken ct)
    {
        if (exchange == null) return;
        ErrorMessage = null;
        try
        {
            var result = await _facade.UnlinkExchangeAsync(exchange.Endpoint, ct);
            if (result.IsFailure)
            {
                ErrorMessage = $"Unlink failed: {result.Error.Description}";
            }
            else
            {
                await RefreshExchangesAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Unlink error: {ex.Message}";
        }
    }
}
