// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Models;

using CommunityToolkit.Mvvm.ComponentModel;
using Percolator.Desktop.Features.Chats.Services;

/// <summary>
/// Presentation model for one pickable emoji tile in the EmojiPickerFlyout grid or
/// recents strip (F4). <see cref="IsSelected"/> drives the keyboard-navigation
/// highlight; glyph/name surface from the backing <see cref="EmojiCatalogEntry"/>.
/// </summary>
public sealed partial class EmojiPickerItemModel : ObservableObject
{
    public EmojiPickerItemModel(EmojiCatalogEntry entry)
    {
        Entry = entry;
    }

    public EmojiCatalogEntry Entry { get; }

    public string Glyph => Entry.Glyph;

    public string Name => Entry.Name;

    public bool IsNerdGlyph => Entry.IsNerdGlyph;

    /// <summary>Keyboard-highlight flag for arrow-key navigation in the grid.</summary>
    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>
/// Presentation model for one category tab in the EmojiPickerFlyout tab strip.
/// <see cref="IsSelected"/> mirrors the VM's selected category for tab styling.
/// </summary>
public sealed partial class EmojiPickerCategoryModel : ObservableObject
{
    public EmojiPickerCategoryModel(string name)
    {
        Name = name;
    }

    public string Name { get; }

    /// <summary>Tab-highlight flag while this category is the browse source.</summary>
    [ObservableProperty]
    private bool _isSelected;
}
