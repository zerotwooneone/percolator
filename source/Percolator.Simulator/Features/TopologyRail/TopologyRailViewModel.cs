// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.TopologyRail;

using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ObservableCollections;
using Percolator.Common.Windowing;
using Percolator.Simulator.Features.Dialogs;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.State.Models;
using Percolator.Simulator.Features.Topology;
using R3;

public sealed partial class TopologyRailViewModel : ViewModelBase
{
    private readonly ISimulatorTopologyStateService _topologyState;
    private readonly IWindowManager _windowManager;

    public ObservableCollection<ExchangeRailItemViewModel> Exchanges { get; } = new();
    public ObservableCollection<PersonaRailItemViewModel> Personas { get; } = new();

    [ObservableProperty]
    private string _exchangesHeader = "EXCHANGES (RELAYS) (0)";

    [ObservableProperty]
    private string _personasHeader = "PERSONAS (0)";

    [ObservableProperty]
    private ExchangeRailItemViewModel? _selectedExchange;

    [ObservableProperty]
    private PersonaRailItemViewModel? _selectedPersona;

    public TopologyRailViewModel(
        ISimulatorTopologyStateService topologyState,
        IWindowManager windowManager)
    {
        _topologyState = topologyState ?? throw new ArgumentNullException(nameof(topologyState));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));

        // Populate initial collections from topology state
        foreach (var ex in _topologyState.Exchanges)
        {
            Exchanges.Add(new ExchangeRailItemViewModel(ex, _topologyState));
        }
        UpdateExchangesHeader();

        foreach (var persona in _topologyState.Personas)
        {
            Personas.Add(new PersonaRailItemViewModel(persona, _topologyState));
        }
        UpdatePersonasHeader();

        // Observe Exchanges collection changes
        _topologyState.Exchanges.ObserveAdd()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(e =>
            {
                var item = new ExchangeRailItemViewModel(e.Value, _topologyState);
                Exchanges.Add(item);
                UpdateExchangesHeader();
            })
            .AddTo(ref Bag);

        _topologyState.Exchanges.ObserveRemove()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(e =>
            {
                var existing = Exchanges.FirstOrDefault(x => x.NodeId == e.Value.NodeId);
                if (existing != null)
                {
                    Exchanges.Remove(existing);
                    existing.Dispose();
                }
                UpdateExchangesHeader();
            })
            .AddTo(ref Bag);

        _topologyState.Exchanges.ObserveReplace()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(e =>
            {
                var existing = Exchanges.FirstOrDefault(x => x.NodeId == e.NewValue.NodeId);
                existing?.Update(e.NewValue);
            })
            .AddTo(ref Bag);

        _topologyState.Exchanges.ObserveReset()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ =>
            {
                foreach (var item in Exchanges)
                {
                    item.Dispose();
                }
                Exchanges.Clear();
                UpdateExchangesHeader();
            })
            .AddTo(ref Bag);

        // Observe Personas collection changes
        _topologyState.Personas.ObserveAdd()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(p =>
            {
                var item = new PersonaRailItemViewModel(p.Value, _topologyState);
                Personas.Add(item);
                UpdatePersonasHeader();
            })
            .AddTo(ref Bag);

        _topologyState.Personas.ObserveRemove()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(p =>
            {
                var existing = Personas.FirstOrDefault(x => x.NodeId == p.Value.NodeId);
                if (existing != null)
                {
                    Personas.Remove(existing);
                    existing.Dispose();
                }
                UpdatePersonasHeader();
            })
            .AddTo(ref Bag);

        _topologyState.Personas.ObserveReplace()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(p =>
            {
                var existing = Personas.FirstOrDefault(x => x.NodeId == p.NewValue.NodeId);
                existing?.Update(p.NewValue);
            })
            .AddTo(ref Bag);

        _topologyState.Personas.ObserveReset()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ =>
            {
                foreach (var item in Personas)
                {
                    item.Dispose();
                }
                Personas.Clear();
                UpdatePersonasHeader();
            })
            .AddTo(ref Bag);

        // Sync with SelectedNode in State Service
        _topologyState.SelectedNode
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(selected =>
            {
                SyncSelection(selected);
            })
            .AddTo(ref Bag);
    }

    private void UpdateExchangesHeader()
    {
        ExchangesHeader = $"EXCHANGES (RELAYS) ({Exchanges.Count})";
    }

    private void UpdatePersonasHeader()
    {
        PersonasHeader = $"PERSONAS ({Personas.Count})";
    }

    private void SyncSelection(SelectedNodeRef? selected)
    {
        if (selected == null)
        {
            SelectedExchange = null;
            SelectedPersona = null;
            foreach (var e in Exchanges) e.IsSelected = false;
            foreach (var p in Personas) p.IsSelected = false;
            return;
        }

        if (selected.Value.Kind == SimulatedNodeKind.Exchange)
        {
            SelectedPersona = null;
            foreach (var p in Personas) p.IsSelected = false;

            var match = Exchanges.FirstOrDefault(x => x.NodeId == selected.Value.NodeId);
            SelectedExchange = match;
            foreach (var e in Exchanges) e.IsSelected = e == match;
        }
        else
        {
            SelectedExchange = null;
            foreach (var e in Exchanges) e.IsSelected = false;

            var match = Personas.FirstOrDefault(x => x.NodeId == selected.Value.NodeId);
            SelectedPersona = match;
            foreach (var p in Personas) p.IsSelected = p == match;
        }
    }

    partial void OnSelectedExchangeChanged(ExchangeRailItemViewModel? value)
    {
        if (value != null)
        {
            _topologyState.SelectNode(new SelectedNodeRef(value.NodeId, SimulatedNodeKind.Exchange));
        }
    }

    partial void OnSelectedPersonaChanged(PersonaRailItemViewModel? value)
    {
        if (value != null)
        {
            _topologyState.SelectNode(new SelectedNodeRef(value.NodeId, SimulatedNodeKind.Persona));
        }
    }

    [RelayCommand]
    public async Task OpenAddExchangeAsync()
    {
        await _windowManager.ShowDialogAsync<AddExchangeDialogViewModel, SimulatedNodeId>();
    }

    [RelayCommand]
    public async Task OpenAddPersonaAsync()
    {
        await _windowManager.ShowDialogAsync<AddPersonaDialogViewModel, SimulatedNodeId>();
    }

    protected override void DisposeCore()
    {
        foreach (var e in Exchanges) e.Dispose();
        foreach (var p in Personas) p.Dispose();
        Exchanges.Clear();
        Personas.Clear();
    }
}
