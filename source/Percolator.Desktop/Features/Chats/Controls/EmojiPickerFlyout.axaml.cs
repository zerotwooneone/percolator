// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Percolator.Desktop.Features.Chats.ViewModels;

namespace Percolator.Desktop.Features.Chats.Controls;

/// <summary>
/// Searchable emoji picker surface (F4). The host supplies an
/// <see cref="EmojiPickerViewModel"/> via DataContext (flyout content) or ctor
/// injection; this control only forwards VM events and routes arrow-key nav while
/// the search box holds focus ([CB-001] view mechanics only).
/// </summary>
public partial class EmojiPickerFlyout : UserControl
{
    private EmojiPickerViewModel? _wiredViewModel;

    /// <summary>Previewer/XAML ctor — the host assigns DataContext.</summary>
    public EmojiPickerFlyout()
        : this(null!)
    {
    }

    public EmojiPickerFlyout(EmojiPickerViewModel? viewModel)
    {
        InitializeComponent();
        if (viewModel is not null)
        {
            DataContext = viewModel;
        }

        DataContextChanged += (_, _) => Rewire();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Forwarded VM event: chosen glyph (insert into composer or add reaction).</summary>
    public event Action<string>? EmojiPicked;

    /// <summary>Forwarded VM event: host should hide the containing Flyout.</summary>
    public event EventHandler? DismissRequested;

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        Rewire();
        SearchBox.Focus();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        Unwire();
    }

    private void Rewire()
    {
        Unwire();
        if (DataContext is EmojiPickerViewModel vm)
        {
            vm.EmojiPicked += OnEmojiPicked;
            vm.DismissRequested += OnDismissRequested;
            vm.TileScrollRequested += OnTileScrollRequested;
            _wiredViewModel = vm;
        }
    }

    private void Unwire()
    {
        if (_wiredViewModel is null)
        {
            return;
        }

        _wiredViewModel.EmojiPicked -= OnEmojiPicked;
        _wiredViewModel.DismissRequested -= OnDismissRequested;
        _wiredViewModel.TileScrollRequested -= OnTileScrollRequested;
        _wiredViewModel = null;
    }

    private void OnEmojiPicked(string glyph) => EmojiPicked?.Invoke(glyph);

    private void OnDismissRequested() => DismissRequested?.Invoke(this, EventArgs.Empty);

    // Bring the keyboard-highlighted tile into the viewport; a no-op for
    // still-virtualized rows ([CB-001] view mechanic only).
    private void OnTileScrollRequested(int index)
    {
        EmojiRepeater.TryGetElement(index)?.BringIntoView();
    }

    // Arrow-key tile navigation while typing in the search box; Enter/Escape are
    // UserControl KeyBindings (also work when the box has focus). Left/Right are
    // routed to the grid, trading off text-caret movement while the picker is open.
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not EmojiPickerViewModel vm)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                vm.MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.Right:
                vm.MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                vm.MoveSelection(-EmojiPickerViewModel.GridColumns);
                e.Handled = true;
                break;
            case Key.Down:
                vm.MoveSelection(EmojiPickerViewModel.GridColumns);
                e.Handled = true;
                break;
        }
    }
}
