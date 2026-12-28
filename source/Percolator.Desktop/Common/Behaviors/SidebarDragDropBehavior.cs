// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Behaviors;

using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Reactive;

/// <summary>
/// Where a drop lands relative to the hovered element.
/// </summary>
public enum SidebarDropZone
{
    /// <summary>Insert before the target item.</summary>
    Before,
    /// <summary>Insert after the target item.</summary>
    After,
    /// <summary>Group onto / move into the target item (folders only).</summary>
    Into,
}

/// <summary>Payload passed to <c>DropCommand</c> on a completed sidebar drop.</summary>
public sealed record SidebarDropCommandArgs(object Source, object Target, SidebarDropZone Zone);

/// <summary>
/// Attached drag-and-drop behavior for the Left Rail and Right Sidebar lists ([DESK-13]).
/// <para>
/// <see cref="IsDragSourceProperty"/> makes an element initiate a drag of its <c>DataContext</c>.
/// <see cref="AcceptsDropProperty"/> makes an element a drop target; the drop zone is computed
/// from the pointer's vertical position: with <see cref="AllowFolderDropProperty"/> the top and
/// bottom 25% mean before/after and the middle 50% means into/group; otherwise top and bottom
/// halves mean before/after.
/// </para>
/// On drop, <see cref="DropCommandProperty"/> executes with a <see cref="SidebarDropCommandArgs"/>.
/// </summary>
public static class SidebarDragDropBehavior
{
    /// <summary>Data format carrying the dragged item's <c>DataContext</c> object reference.</summary>
    public static readonly DataFormat<object> ItemDataFormat =
        DataFormat.CreateInProcessFormat<object>("percolator-sidebar-item");

    private const double DragThresholdPixels = 4.0;

    public static readonly AttachedProperty<bool> IsDragSourceProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsDragSource", typeof(SidebarDragDropBehavior));

    public static readonly AttachedProperty<bool> AcceptsDropProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("AcceptsDrop", typeof(SidebarDragDropBehavior));

    public static readonly AttachedProperty<bool> AllowFolderDropProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("AllowFolderDrop", typeof(SidebarDragDropBehavior));

    public static readonly AttachedProperty<ICommand?> DropCommandProperty =
        AvaloniaProperty.RegisterAttached<Control, ICommand?>("DropCommand", typeof(SidebarDragDropBehavior));

    private static readonly AttachedProperty<PointerPressedEventArgs?> PressedArgsProperty =
        AvaloniaProperty.RegisterAttached<Control, PointerPressedEventArgs?>("PressedArgs", typeof(SidebarDragDropBehavior));

    static SidebarDragDropBehavior()
    {
        IsDragSourceProperty.Changed.Subscribe(new AnonymousObserver<AvaloniaPropertyChangedEventArgs<bool>>(e =>
        {
            if (e.Sender is not Control control) return;
            if (e.NewValue.GetValueOrDefault())
            {
                control.AddHandler(InputElement.PointerPressedEvent, OnDragSourcePointerPressed, handledEventsToo: true);
                control.AddHandler(InputElement.PointerMovedEvent, OnDragSourcePointerMoved, handledEventsToo: true);
                control.AddHandler(InputElement.PointerReleasedEvent, OnDragSourcePointerReleased, handledEventsToo: true);
            }
            else
            {
                control.RemoveHandler(InputElement.PointerPressedEvent, OnDragSourcePointerPressed);
                control.RemoveHandler(InputElement.PointerMovedEvent, OnDragSourcePointerMoved);
                control.RemoveHandler(InputElement.PointerReleasedEvent, OnDragSourcePointerReleased);
            }
        }));

        AcceptsDropProperty.Changed.Subscribe(new AnonymousObserver<AvaloniaPropertyChangedEventArgs<bool>>(e =>
        {
            if (e.Sender is not Control control) return;
            if (e.NewValue.GetValueOrDefault())
            {
                DragDrop.SetAllowDrop(control, true);
                control.AddHandler(DragDrop.DragOverEvent, OnTargetDragOver);
                control.AddHandler(DragDrop.DropEvent, OnTargetDrop);
            }
            else
            {
                DragDrop.SetAllowDrop(control, false);
                control.RemoveHandler(DragDrop.DragOverEvent, OnTargetDragOver);
                control.RemoveHandler(DragDrop.DropEvent, OnTargetDrop);
            }
        }));
    }

    public static void SetIsDragSource(Control control, bool value) => control.SetValue(IsDragSourceProperty, value);
    public static bool GetIsDragSource(Control control) => control.GetValue(IsDragSourceProperty);

    public static void SetAcceptsDrop(Control control, bool value) => control.SetValue(AcceptsDropProperty, value);
    public static bool GetAcceptsDrop(Control control) => control.GetValue(AcceptsDropProperty);

    public static void SetAllowFolderDrop(Control control, bool value) => control.SetValue(AllowFolderDropProperty, value);
    public static bool GetAllowFolderDrop(Control control) => control.GetValue(AllowFolderDropProperty);

    public static void SetDropCommand(Control control, ICommand? value) => control.SetValue(DropCommandProperty, value);
    public static ICommand? GetDropCommand(Control control) => control.GetValue(DropCommandProperty);

    private static void OnDragSourcePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control control && e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
        {
            control.SetValue(PressedArgsProperty, e);
        }
    }

    private static void OnDragSourcePointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Control control || control.GetValue(PressedArgsProperty) is not { } pressedArgs)
        {
            return;
        }

        var point = e.GetCurrentPoint(control);
        if (!point.Properties.IsLeftButtonPressed || control.DataContext is null)
        {
            control.SetValue(PressedArgsProperty, null);
            return;
        }

        var delta = point.Position - pressedArgs.GetPosition(control);
        if (Math.Abs(delta.X) < DragThresholdPixels && Math.Abs(delta.Y) < DragThresholdPixels)
        {
            return;
        }

        control.SetValue(PressedArgsProperty, null);
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(ItemDataFormat, control.DataContext));
        _ = DragDrop.DoDragDropAsync(pressedArgs, data, DragDropEffects.Move);
    }

    private static void OnDragSourcePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is Control control)
        {
            control.SetValue(PressedArgsProperty, null);
        }
    }

    private static void OnTargetDragOver(object? sender, DragEventArgs e)
    {
        var control = (Control)sender!;
        if (!e.DataTransfer.Contains(ItemDataFormat)
            || e.DataTransfer.TryGetValue(ItemDataFormat) is not { } source
            || control.DataContext is not { } target
            || ReferenceEquals(source, target))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        e.DragEffects = DragDropEffects.Move;
        e.Handled = true;
    }

    private static void OnTargetDrop(object? sender, DragEventArgs e)
    {
        var control = (Control)sender!;
        var source = e.DataTransfer.TryGetValue(ItemDataFormat);
        var target = control.DataContext;
        var command = GetDropCommand(control);
        e.Handled = true;
        if (source is null || target is null || command is null || ReferenceEquals(source, target))
        {
            return;
        }

        var args = new SidebarDropCommandArgs(source, target, ComputeZone(control, e));
        if (command.CanExecute(args))
        {
            command.Execute(args);
        }
    }

    private static SidebarDropZone ComputeZone(Control control, DragEventArgs e)
    {
        var fraction = e.GetPosition(control).Y / Math.Max(1.0, control.Bounds.Height);
        if (GetAllowFolderDrop(control))
        {
            return fraction < 0.25 ? SidebarDropZone.Before
                : fraction > 0.75 ? SidebarDropZone.After
                : SidebarDropZone.Into;
        }

        return fraction < 0.5 ? SidebarDropZone.Before : SidebarDropZone.After;
    }
}
