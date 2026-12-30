// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using R3;

/// <summary>
/// Curated emoji/Nerd-glyph catalog backing <see cref="EmojiPickerFlyout"/> (F4).
/// The Unicode half loads from the embedded <c>Assets/Data/emoji-catalog.json</c>
/// (manifest resource, so plain NUnit tests resolve it without an Avalonia runtime);
/// the "Nerd / Dev" half comes from <see cref="NerdGlyphCatalogData"/> so each glyph
/// stays an auditable hex codepoint. Recents persist per-persona via
/// <see cref="IDesktopSettingsRepository"/> under <c>Chat.EmojiRecents.{persona:N}</c>
/// as a JSON array of glyph strings (presentation state only — never secrets).
/// </summary>
public sealed class EmojiCatalogService : IEmojiCatalogService, IDisposable
{
    /// <summary>Ordering-only pseudo-category mapped to the persona's recents list.</summary>
    public const string FrequentlyUsedCategoryName = "Frequently Used";

    /// <summary>Cap for persisted recents (16–24 per F4 spec; 20 chosen).</summary>
    public const int RecentsCap = 20;

    private static readonly string[] OrderedCategories =
    [
        FrequentlyUsedCategoryName,
        "Smileys & Emotion",
        "Gestures & People",
        "Hearts & Reactions",
        "Nature & Animals",
        "Food & Drink",
        "Activities",
        "Travel & Places",
        "Tech & Objects",
        "Symbols & Flags",
        NerdGlyphCatalogData.CategoryName,
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IDesktopSettingsRepository _settings;
    private readonly ICurrentPersonaService _currentPersona;
    private readonly ILogger<EmojiCatalogService> _logger;
    private readonly SemaphoreSlim _recentsLock = new(1, 1);
    private readonly IReadOnlyList<EmojiCatalogEntry> _entries;
    private readonly Dictionary<string, EmojiCatalogEntry> _byGlyph;
    private readonly Dictionary<string, List<EmojiCatalogEntry>> _byCategory;

    private DisposableBag _bag;
    private List<string>? _recents;
    private string? _recentsKey;
    private bool _recentsLoadStarted;

    public EmojiCatalogService(
        IDesktopSettingsRepository settings,
        ICurrentPersonaService currentPersona,
        ILogger<EmojiCatalogService> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _currentPersona = currentPersona ?? throw new ArgumentNullException(nameof(currentPersona));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _entries = LoadCatalog();
        _byGlyph = _entries
            .GroupBy(e => e.Glyph, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        _byCategory = _entries
            .GroupBy(e => e.Category, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        // Invalidate + re-warm the recents cache when the active persona flips.
        _currentPersona.CurrentPersonaChanged
            .Subscribe(_ => InvalidateRecents())
            .AddTo(ref _bag);

        WarmRecents();
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Categories => OrderedCategories;

    /// <inheritdoc />
    public IReadOnlyList<EmojiCatalogEntry> GetCategory(string category)
    {
        if (string.Equals(category, FrequentlyUsedCategoryName, StringComparison.Ordinal))
        {
            return GetRecents();
        }

        return category is not null && _byCategory.TryGetValue(category, out var list)
            ? list
            : Array.Empty<EmojiCatalogEntry>();
    }

    /// <inheritdoc />
    public IReadOnlyList<EmojiCatalogEntry> Search(string query)
    {
        var trimmed = query?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return Array.Empty<EmojiCatalogEntry>();
        }

        // Prefix hits on name/shortcode rank first; remaining substring hits follow,
        // each bucket in stable catalog order.
        var prefix = new List<EmojiCatalogEntry>();
        var substring = new List<EmojiCatalogEntry>();

        foreach (var entry in _entries)
        {
            if (entry.Name.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)
                || entry.Shortcodes.Any(s => s.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                prefix.Add(entry);
            }
            else if (entry.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || entry.Shortcodes.Any(s => s.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                || entry.Keywords.Any(k => k.Contains(trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                substring.Add(entry);
            }
        }

        prefix.AddRange(substring);
        return prefix;
    }

    /// <inheritdoc />
    public IReadOnlyList<EmojiCatalogEntry> GetRecents()
    {
        WarmRecents();
        if (_recents is null)
        {
            return Array.Empty<EmojiCatalogEntry>();
        }

        var result = new List<EmojiCatalogEntry>(_recents.Count);
        foreach (var glyph in _recents)
        {
            if (_byGlyph.TryGetValue(glyph, out var entry))
            {
                result.Add(entry);
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task RecordRecentAsync(string glyph, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(glyph))
        {
            return;
        }

        var key = RecentsKey();
        await _recentsLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureRecentsLoadedAsync(key, ct).ConfigureAwait(false);

            // Rebuild + atomic-swap: GetRecents iterates the list off-lock, so the
            // in-memory list must never be mutated in place.
            var existing = _recents ?? new List<string>();
            var list = new List<string>(Math.Min(existing.Count + 1, RecentsCap)) { glyph };
            foreach (var g in existing)
            {
                if (!string.Equals(g, glyph, StringComparison.Ordinal))
                {
                    list.Add(g);
                }

                if (list.Count >= RecentsCap)
                {
                    break;
                }
            }

            _recents = list;

            if (key is not null)
            {
                try
                {
                    await _settings.SetAppSettingAsync(key, JsonSerializer.Serialize(list), ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to persist emoji recents — keeping in-memory list");
                }
            }
        }
        finally
        {
            _recentsLock.Release();
        }
    }

    /// <summary>
    /// Forces the recents cache to hydrate for the current persona. Internal so
    /// unit tests can deterministically await persistence round-trips before
    /// asserting on the synchronous <see cref="GetRecents"/> snapshot.
    /// </summary>
    internal async Task EnsureRecentsLoadedForCurrentPersonaAsync(CancellationToken ct = default)
    {
        var key = RecentsKey();
        await _recentsLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureRecentsLoadedAsync(key, ct).ConfigureAwait(false);
        }
        finally
        {
            _recentsLock.Release();
        }
    }

    private string? RecentsKey()
    {
        var persona = _currentPersona.CurrentPersona;
        return persona is null
            ? null
            : $"Chat.EmojiRecents.{persona.IdentityId.Value:N}";
    }

    private void InvalidateRecents()
    {
        _recents = null;
        _recentsKey = null;
        _recentsLoadStarted = false;
        WarmRecents();
    }

    private void WarmRecents()
    {
        if (_recentsLoadStarted)
        {
            return;
        }

        var key = RecentsKey();
        if (key is null)
        {
            return;
        }

        _recentsLoadStarted = true;
        _ = LoadRecentsAsync(key);
    }

    private async Task LoadRecentsAsync(string key)
    {
        try
        {
            var raw = await _settings.GetAppSettingAsync(key).ConfigureAwait(false);
            await _recentsLock.WaitAsync().ConfigureAwait(false);
            try
            {
                // Only adopt the read if it still belongs to the persona it was fetched for.
                if (string.Equals(_recentsKey ?? RecentsKey(), key, StringComparison.Ordinal))
                {
                    _recents ??= ParseRecents(raw);
                    _recentsKey = key;
                }
            }
            finally
            {
                _recentsLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load emoji recents — starting empty");
        }
    }

    private async Task EnsureRecentsLoadedAsync(string? key, CancellationToken ct)
    {
        var effectiveKey = key ?? "transient";
        if (_recents is not null && string.Equals(_recentsKey, effectiveKey, StringComparison.Ordinal))
        {
            return;
        }

        if (key is null)
        {
            _recents ??= new List<string>();
            _recentsKey = "transient";
            return;
        }

        var raw = await _settings.GetAppSettingAsync(key, ct).ConfigureAwait(false);
        _recents = ParseRecents(raw);
        _recentsKey = key;
        _recentsLoadStarted = true;
    }

    private List<string> ParseRecents(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return new List<string>();
        }

        try
        {
            var glyphs = JsonSerializer.Deserialize<List<string>>(raw);
            var list = glyphs?
                .Where(g => !string.IsNullOrEmpty(g) && _byGlyph.ContainsKey(g))
                .Distinct(StringComparer.Ordinal)
                .ToList() ?? new List<string>();
            if (list.Count > RecentsCap)
            {
                list.RemoveRange(RecentsCap, list.Count - RecentsCap);
            }

            return list;
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Corrupt emoji recents payload — resetting");
            return new List<string>();
        }
    }

    private static IReadOnlyList<EmojiCatalogEntry> LoadCatalog()
    {
        var entries = new List<EmojiCatalogEntry>(LoadJsonEntries());
        entries.AddRange(NerdGlyphCatalogData.Entries);
        return entries;
    }

    private static List<EmojiCatalogEntry> LoadJsonEntries()
    {
        var assembly = typeof(EmojiCatalogService).Assembly;
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("emoji-catalog.json", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Embedded emoji-catalog.json resource not found.");

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Cannot open embedded resource '{resourceName}'.");
        var rows = JsonSerializer.Deserialize<List<CatalogRow>>(stream, JsonOptions)
            ?? throw new InvalidOperationException("emoji-catalog.json deserialized to null.");

        var entries = new List<EmojiCatalogEntry>(rows.Count);
        foreach (var row in rows)
        {
            if (string.IsNullOrEmpty(row.Glyph))
            {
                continue;
            }

            var category = row.Category ?? "Symbols & Flags";
            if (!OrderedCategories.Contains(category, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    $"emoji-catalog.json entry '{row.Glyph}' uses unknown category '{category}'.");
            }

            entries.Add(new EmojiCatalogEntry(
                row.Glyph,
                row.Name ?? row.Glyph,
                row.Shortcodes ?? new List<string>(),
                row.Keywords ?? new List<string>(),
                category,
                row.IsNerdGlyph));
        }

        return entries;
    }

    public void Dispose()
    {
        _bag.Dispose();
        _recentsLock.Dispose();
    }

    private sealed class CatalogRow
    {
        public string? Glyph { get; set; }

        public string? Name { get; set; }

        public List<string>? Shortcodes { get; set; }

        public List<string>? Keywords { get; set; }

        public string? Category { get; set; }

        [JsonPropertyName("isNerdGlyph")]
        public bool IsNerdGlyph { get; set; }
    }
}
