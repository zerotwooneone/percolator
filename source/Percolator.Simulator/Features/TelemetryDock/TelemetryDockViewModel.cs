// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.
namespace Percolator.Simulator.Features.TelemetryDock;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Telemetry;
using R3;

public sealed partial class TelemetryDockViewModel : ViewModelBase
{
    private readonly IProtocolTelemetryStateService _telemetryState;
    private readonly ISimulatorTopologyStateService? _topologyState;
    private readonly List<TelemetryEventItemModel> _allEvents = new();
    private readonly object _lock = new();

    [ObservableProperty]
    private string _headerText = "PROTOCOL TELEMETRY & WIRE INSPECTOR (0 events)";

    [ObservableProperty]
    private int _eventCount;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _selectedNodeFilter = "All Nodes";

    [ObservableProperty]
    private bool _isGrpcCategoryActive = true;

    [ObservableProperty]
    private bool _isOutboxCategoryActive = true;

    [ObservableProperty]
    private bool _isSecurityCategoryActive = true;

    [ObservableProperty]
    private bool _isChaosCategoryActive = true;

    [ObservableProperty]
    private bool _isAutoScrollEnabled = true;

    [ObservableProperty]
    private bool _isDetailPaneOpen;

    [ObservableProperty]
    private TelemetryEventItemModel? _selectedEvent;

    public ObservableCollection<string> NodeFilters { get; } = new() { "All Nodes" };

    public ObservableCollection<TelemetryEventItemModel> FilteredEvents { get; } = new();

    public TelemetryDockViewModel(
        IProtocolTelemetryStateService telemetryState,
        ISimulatorTopologyStateService? topologyState = null)
    {
        _telemetryState = telemetryState ?? throw new ArgumentNullException(nameof(telemetryState));
        _topologyState = topologyState;

        // Initialize from existing telemetry state events
        lock (_lock)
        {
            foreach (var evt in _telemetryState.Events)
            {
                var item = new TelemetryEventItemModel(evt);
                _allEvents.Add(item);
                TrackNodeLabel(item.SourceLabel);
                TrackNodeLabel(item.DestinationLabel);
            }
        }
        ApplyFilter();

        // Subscribe to live telemetry events
        _telemetryState.EventRecorded
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(evt =>
            {
                var item = new TelemetryEventItemModel(evt);
                lock (_lock)
                {
                    _allEvents.Add(item);
                    TrackNodeLabel(item.SourceLabel);
                    TrackNodeLabel(item.DestinationLabel);
                }

                EventCount = _allEvents.Count;
                HeaderText = $"PROTOCOL TELEMETRY & WIRE INSPECTOR ({EventCount} events, {FilteredEvents.Count} visible)";

                if (MatchesFilter(item))
                {
                    FilteredEvents.Add(item);
                }
            })
            .AddTo(ref Bag);

        // Debounced search text observer (150ms)
        this.ObservePropertyChanged(vm => vm.SearchText)
            .Debounce(TimeSpan.FromMilliseconds(150))
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => ApplyFilter())
            .AddTo(ref Bag);

        // Immediate filter changes for toggles and node picker
        this.ObservePropertyChanged(vm => vm.SelectedNodeFilter)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => ApplyFilter())
            .AddTo(ref Bag);

        this.ObservePropertyChanged(vm => vm.IsGrpcCategoryActive)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => ApplyFilter())
            .AddTo(ref Bag);

        this.ObservePropertyChanged(vm => vm.IsOutboxCategoryActive)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => ApplyFilter())
            .AddTo(ref Bag);

        this.ObservePropertyChanged(vm => vm.IsSecurityCategoryActive)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => ApplyFilter())
            .AddTo(ref Bag);

        this.ObservePropertyChanged(vm => vm.IsChaosCategoryActive)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => ApplyFilter())
            .AddTo(ref Bag);

        // Track selected event to open details drawer
        this.ObservePropertyChanged(vm => vm.SelectedEvent)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(selected =>
            {
                if (selected != null)
                {
                    IsDetailPaneOpen = true;
                }
            })
            .AddTo(ref Bag);
    }

    private void TrackNodeLabel(string label)
    {
        if (!string.IsNullOrWhiteSpace(label) && !NodeFilters.Contains(label))
        {
            NodeFilters.Add(label);
        }
    }

    private bool MatchesFilter(TelemetryEventItemModel item)
    {
        // Category filters
        bool categoryAllowed = item.Category switch
        {
            TelemetryCategory.GrpcCall => IsGrpcCategoryActive,
            TelemetryCategory.OutboxJob => IsOutboxCategoryActive,
            TelemetryCategory.SecurityEvent => IsSecurityCategoryActive,
            TelemetryCategory.ErrorAndChaos => IsChaosCategoryActive,
            _ => true
        };

        if (!categoryAllowed)
        {
            return false;
        }

        // Node filter
        if (!string.IsNullOrEmpty(SelectedNodeFilter) && SelectedNodeFilter != "All Nodes")
        {
            bool nodeMatches = string.Equals(item.SourceLabel, SelectedNodeFilter, StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(item.DestinationLabel, SelectedNodeFilter, StringComparison.OrdinalIgnoreCase);
            if (!nodeMatches)
            {
                return false;
            }
        }

        // Search text
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var query = SearchText.Trim();
            bool textMatches = item.RpcOrEventName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                               item.SourceLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                               item.DestinationLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                               item.TargetOrPayloadId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                               item.StatusText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                               (item.RawDetailsJson?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
            if (!textMatches)
            {
                return false;
            }
        }

        return true;
    }

    private void ApplyFilter()
    {
        List<TelemetryEventItemModel> matches;
        lock (_lock)
        {
            matches = _allEvents.Where(MatchesFilter).ToList();
        }

        FilteredEvents.Clear();
        foreach (var item in matches)
        {
            FilteredEvents.Add(item);
        }

        EventCount = _allEvents.Count;
        HeaderText = $"PROTOCOL TELEMETRY & WIRE INSPECTOR ({EventCount} events, {FilteredEvents.Count} visible)";
    }

    [RelayCommand]
    public void Clear()
    {
        _telemetryState.Clear();
        lock (_lock)
        {
            _allEvents.Clear();
        }
        FilteredEvents.Clear();
        SelectedEvent = null;
        IsDetailPaneOpen = false;
        EventCount = 0;
        HeaderText = "PROTOCOL TELEMETRY & WIRE INSPECTOR (0 events)";
    }

    [RelayCommand]
    public void CloseDetailPane()
    {
        IsDetailPaneOpen = false;
    }

    [RelayCommand]
    public void ToggleDetailPane()
    {
        IsDetailPaneOpen = !IsDetailPaneOpen;
    }
}
