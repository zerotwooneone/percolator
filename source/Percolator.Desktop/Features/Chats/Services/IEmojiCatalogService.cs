// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// One pickable glyph in the emoji catalog. Nerd Font glyphs carry
/// <see cref="IsNerdGlyph"/> so the picker can group them in their own tab and the
/// renderer can apply the composite font family.
/// </summary>
public sealed record EmojiCatalogEntry(
    string Glyph,
    string Name,
    IReadOnlyList<string> Shortcodes,
    IReadOnlyList<string> Keywords,
    string Category,
    bool IsNerdGlyph);

/// <summary>
/// Read side of the curated emoji/Nerd-glyph catalog (F4). The catalog ships ~250–350
/// Unicode emoji + ~80–120 curated Nerd glyphs as an embedded data set; search is
/// substring/prefix match across name, shortcodes, and keywords. Recents persist per
/// persona via <c>IDesktopSettingsRepository</c>.
/// </summary>
public interface IEmojiCatalogService
{
    /// <summary>Ordered category labels ("Frequently Used" first, then catalog groups, "Nerd / Dev" last).</summary>
    IReadOnlyList<string> Categories { get; }

    /// <summary>All entries in a category, in catalog order.</summary>
    IReadOnlyList<EmojiCatalogEntry> GetCategory(string category);

    /// <summary>Instant substring/prefix match across name, shortcodes, and keywords.</summary>
    IReadOnlyList<EmojiCatalogEntry> Search(string query);

    /// <summary>The persona's recent picks (most recent first, capped).</summary>
    IReadOnlyList<EmojiCatalogEntry> GetRecents();

    /// <summary>Records a pick for the recents list (deduped, most-recent-first).</summary>
    Task RecordRecentAsync(string glyph, CancellationToken ct = default);
}
