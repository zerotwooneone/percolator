// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ObservableCollections;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.ViewModels;
using R3;

/// <summary>
/// Host-agnostic ViewModel for <see cref="Percolator.Desktop.Features.Chats.Controls.EmojiPickerFlyout"/>
/// (F4). The same VM backs quick-react picking AND composer emoji insertion — a host
/// never owns pick semantics. Hosts subscribe to <see cref="EmojiPicked"/> for the
/// chosen glyph (insert at CaretIndex, or toggle a reaction + dismiss) and to
/// <see cref="DismissRequested"/> to close the containing flyout on Escape.
/// The pseudo-category "Frequently Used" surfaces through <see cref="Recents"/> —
/// category tabs list only real catalog sections (recents strip renders separately).
/// </summary>
public sealed partial class EmojiPickerViewModel : ViewModelBase
{
    /// <summary>Fixed grid column count; row = GridColumns tiles (VIEW-005 virtualized grid).</summary>
    public const int GridColumns = 8;

    /// <summary>~50ms search debounce to keep keystrokes off the UI path (R3-012).</summary>
    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(50);

    private readonly IEmojiCatalogService _catalog;

    private readonly ObservableList<EmojiPickerItemModel> _tiles = new();
    private readonly ObservableList<EmojiPickerItemModel> _recents = new();

    /// <summary>Debounced search text; blank falls back to the selected category browse view.</summary>
    [ObservableProperty]
    private string _searchQuery = string.Empty;

    /// <summary>Selected catalog category for browse mode (ignored while searching).</summary>
    [ObservableProperty]
    private string? _selectedCategory;

    /// <summary>Keyboard-focused tile index within <see cref="Tiles"/> (-1 = none).</summary>
    [ObservableProperty]
    private int _selectedIndex = -1;

    [ObservableProperty]
    private bool _hasRecents;

    [ObservableProperty]
    private bool _showEmptyState;

    /// <summary>True while a non-empty search query drives the grid contents.</summary>
    [ObservableProperty]
    private bool _isSearchActive;

    /// <summary>Raised after a pick is recorded; arg is the chosen glyph string.</summary>
    public event Action<string>? EmojiPicked;

    /// <summary>Raised on Escape — the host hides the containing Flyout.</summary>
    public event Action? DismissRequested;

    /// <summary>Raised when the keyboard-highlighted tile index changes; arg is the index to scroll into view.</summary>
    public event Action<int>? TileScrollRequested;

    /// <summary>Ordered category labels incl. "Frequently Used" first and "Nerd / Dev" last.</summary>
    public IReadOnlyList<string> Categories { get; }

    /// <summary>Tab strip items — real catalog sections only ("Frequently Used" is the recents strip).</summary>
    public IReadOnlyList<EmojiPickerCategoryModel> CategoryTabs { get; }

    public INotifyCollectionChangedSynchronizedViewList<EmojiPickerItemModel> Tiles { get; }

    public INotifyCollectionChangedSynchronizedViewList<EmojiPickerItemModel> Recents { get; }

    public EmojiPickerViewModel(
        IEmojiCatalogService catalog,
        TimeProvider timeProvider)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        ArgumentNullException.ThrowIfNull(timeProvider);

        var tilesView = _tiles.CreateView(x => x);
        Tiles = SynchronizationContext.Current != null
            ? tilesView.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : tilesView.ToNotifyCollectionChanged();
        Tiles.AddTo(ref Bag);
        tilesView.AddTo(ref Bag);

        var recentsView = _recents.CreateView(x => x);
        Recents = SynchronizationContext.Current != null
            ? recentsView.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : recentsView.ToNotifyCollectionChanged();
        Recents.AddTo(ref Bag);
        recentsView.AddTo(ref Bag);

        Categories = _catalog.Categories;
        CategoryTabs = Categories
            .Where(c => !string.Equals(c, EmojiCatalogService.FrequentlyUsedCategoryName, StringComparison.Ordinal))
            .Select(c => new EmojiPickerCategoryModel(c))
            .ToList();
        SelectCategory(CategoryTabs.FirstOrDefault()?.Name);

        RefreshRecents();
        RebuildTiles();

        this.ObservePropertyChanged(x => x.SearchQuery)
            .Debounce(SearchDebounce, timeProvider)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => RebuildTiles())
            .AddTo(ref Bag);
    }

    partial void OnSelectedCategoryChanged(string? value)
    {
        if (!IsSearchActive)
        {
            RebuildTiles();
        }
    }

    /// <summary>Category tab click: switch browse source and flag the selected tab.</summary>
    [RelayCommand]
    private void SelectCategory(string? category)
    {
        SelectedCategory = category;
        foreach (var tab in CategoryTabs)
        {
            tab.IsSelected = string.Equals(tab.Name, category, StringComparison.Ordinal);
        }
    }

    /// <summary>Moves the keyboard highlight by <paramref name="delta"/> tiles (row stride = GridColumns).</summary>
    public void MoveSelection(int delta)
    {
        if (_tiles.Count == 0)
        {
            return;
        }

        SetSelectedIndex(Math.Clamp(SelectedIndex + delta, 0, _tiles.Count - 1));
    }

    private void SetSelectedIndex(int index)
    {
        if (SelectedIndex >= 0 && SelectedIndex < _tiles.Count)
        {
            _tiles[SelectedIndex].IsSelected = false;
        }

        SelectedIndex = index;

        if (index >= 0 && index < _tiles.Count)
        {
            _tiles[index].IsSelected = true;
            TileScrollRequested?.Invoke(index);
        }
    }

    private void RebuildTiles()
    {
        var query = SearchQuery?.Trim() ?? string.Empty;
        IsSearchActive = query.Length > 0;

        var source = IsSearchActive
            ? _catalog.Search(query)
            : (SelectedCategory is not null
                ? _catalog.GetCategory(SelectedCategory)
                : Array.Empty<EmojiCatalogEntry>());

        _tiles.Clear();
        foreach (var entry in source)
        {
            _tiles.Add(new EmojiPickerItemModel(entry));
        }

        ShowEmptyState = _tiles.Count == 0;
        SetSelectedIndex(_tiles.Count > 0 ? 0 : -1);
    }

    private void RefreshRecents()
    {
        _recents.Clear();
        foreach (var entry in _catalog.GetRecents())
        {
            _recents.Add(new EmojiPickerItemModel(entry));
        }

        HasRecents = _recents.Count > 0;
    }

    /// <summary>Pick a tile (click or Enter): persist the recent, then surface the glyph to the host.</summary>
    [RelayCommand]
    private async Task PickEmojiAsync(EmojiPickerItemModel? item)
    {
        if (item is null)
        {
            return;
        }

        await _catalog.RecordRecentAsync(item.Glyph).ConfigureAwait(true);
        RefreshRecents();
        EmojiPicked?.Invoke(item.Glyph);
    }

    /// <summary>Enter picks the highlighted tile (defaults to the first result).</summary>
    [RelayCommand]
    private Task PickSelectedAsync()
    {
        var item = SelectedIndex >= 0 && SelectedIndex < _tiles.Count
            ? _tiles[SelectedIndex]
            : _tiles.FirstOrDefault();
        return PickEmojiAsync(item);
    }

    /// <summary>Escape dismisses — the host listens and hides the Flyout.</summary>
    [RelayCommand]
    private void Dismiss()
    {
        DismissRequested?.Invoke();
    }
}
