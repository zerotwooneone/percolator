namespace Percolator.Simulator.Features.TelemetryDock;

using System;
using System.Collections.Specialized;
using Avalonia.Controls;

public partial class TelemetryDockView : UserControl
{
    private ListBox? _eventsListBox;

    public TelemetryDockView()
    {
        InitializeComponent();
        _eventsListBox = this.FindControl<ListBox>("EventsListBox");
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is TelemetryDockViewModel vm)
        {
            vm.FilteredEvents.CollectionChanged += OnEventsCollectionChanged;
        }
    }

    private void OnEventsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add &&
            DataContext is TelemetryDockViewModel vm &&
            vm.IsAutoScrollEnabled &&
            _eventsListBox != null)
        {
            if (vm.FilteredEvents.Count > 0)
            {
                _eventsListBox.ScrollIntoView(vm.FilteredEvents[^1]);
            }
        }
    }
}
