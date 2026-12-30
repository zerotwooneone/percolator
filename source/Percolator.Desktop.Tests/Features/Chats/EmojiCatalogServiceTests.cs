// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Domain.Identities;
using R3;

[TestFixture]
public sealed class EmojiCatalogServiceTests
{
    private InMemorySettingsRepository _settings = null!;
    private Mock<ICurrentPersonaService> _personaMock = null!;
    private Subject<ActivePersonaModel?> _personaSubject = null!;
    private ActivePersonaModel? _activePersona;
    private ActivePersonaModel _personaA = null!;
    private ActivePersonaModel _personaB = null!;
    private EmojiCatalogService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _settings = new InMemorySettingsRepository();
        _personaSubject = new Subject<ActivePersonaModel?>();
        _personaA = new ActivePersonaModel(PublicIdentityId.New(), "Persona A");
        _personaB = new ActivePersonaModel(PublicIdentityId.New(), "Persona B");
        _activePersona = _personaA;

        _personaMock = new Mock<ICurrentPersonaService>();
        _personaMock.Setup(p => p.CurrentPersona).Returns(() => _activePersona);
        _personaMock.Setup(p => p.CurrentPersonaChanged).Returns(_personaSubject);

        _service = new EmojiCatalogService(
            _settings,
            _personaMock.Object,
            NullLogger<EmojiCatalogService>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        _service.Dispose();
        _personaSubject.Dispose();
    }

    // ---------- Category ordering ----------

    [Test]
    public void Categories_AreOrdered_RecentsFirst_NerdLast()
    {
        _service.Categories.Should().HaveCount(11);
        _service.Categories.First().Should().Be("Frequently Used");
        _service.Categories.Last().Should().Be("Nerd / Dev");
    }

    [Test]
    public void GetCategory_ReturnsEntries_InCatalogOrder()
    {
        var smileys = _service.GetCategory("Smileys & Emotion");
        smileys.Should().NotBeEmpty();
        smileys.Should().OnlyContain(e => e.Category == "Smileys & Emotion");
        smileys.Should().OnlyContain(e => !e.IsNerdGlyph);
    }

    [Test]
    public void GetCategory_NerdDev_ReturnsOnlyNerdGlyphs()
    {
        var nerd = _service.GetCategory("Nerd / Dev");
        nerd.Should().NotBeEmpty();
        nerd.Should().OnlyContain(e => e.IsNerdGlyph);
    }

    [Test]
    public void GetCategory_Unknown_ReturnsEmpty()
    {
        _service.GetCategory("No Such Category").Should().BeEmpty();
        _service.GetCategory(null!).Should().BeEmpty();
    }

    // ---------- Search ----------

    [Test]
    public void Search_Substring_MatchesName()
    {
        var results = _service.Search("rocket");
        results.Should().NotBeEmpty();
        results.Should().Contain(e => e.Glyph == "🚀");
    }

    [Test]
    public void Search_MatchesShortcode()
    {
        var results = _service.Search("thumbsup");
        results.Should().Contain(e => e.Glyph == "👍");
    }

    [Test]
    public void Search_MatchesKeyword()
    {
        var results = _service.Search("lgtm");
        results.Should().NotBeEmpty();
    }

    [Test]
    public void Search_MatchesNerdGlyphsToo()
    {
        var results = _service.Search("nf-fa-terminal");
        results.Should().ContainSingle();
        results[0].IsNerdGlyph.Should().BeTrue();
    }

    [Test]
    public void Search_IsCaseInsensitive()
    {
        _service.Search("ROCKET").Should().NotBeEmpty();
    }

    [Test]
    public void Search_PrefixRanks_BeforeSubstring()
    {
        // "heart_eyes"/"heart" shortcodes and the "heart with arrow" name are
        // prefix hits; "orange heart" only substring-matches and must trail them.
        var results = _service.Search("heart");
        results.Should().NotBeEmpty();
        results[0].Glyph.Should().Be("😍");

        var glyphs = results.Select(e => e.Glyph).ToList();
        glyphs.IndexOf("💘").Should().BeLessThan(glyphs.IndexOf("🧡"));
        glyphs.IndexOf("😍").Should().BeLessThan(glyphs.IndexOf("🥰"));
    }

    [Test]
    public void Search_NoMatch_ReturnsEmpty()
    {
        _service.Search("zzqqxx-nonsense").Should().BeEmpty();
    }

    [Test]
    public void Search_BlankQuery_ReturnsEmpty()
    {
        _service.Search("").Should().BeEmpty();
        _service.Search("   ").Should().BeEmpty();
    }

    // ---------- Recents ----------

    [Test]
    public async Task RecordRecent_Dedupes_MostRecentFirst()
    {
        await _service.RecordRecentAsync("👍");
        await _service.RecordRecentAsync("😂");
        await _service.RecordRecentAsync("👍"); // re-pick — moves to front

        var recents = _service.GetRecents();
        recents.Should().HaveCount(2);
        recents[0].Glyph.Should().Be("👍");
        recents[1].Glyph.Should().Be("😂");
    }

    [Test]
    public async Task RecordRecent_CapsAtTwenty()
    {
        var glyphs = _service.GetCategory("Smileys & Emotion")
            .Select(e => e.Glyph)
            .Take(EmojiCatalogService.RecentsCap + 5)
            .ToList();

        foreach (var glyph in glyphs)
        {
            await _service.RecordRecentAsync(glyph);
        }

        var recents = _service.GetRecents();
        recents.Should().HaveCount(EmojiCatalogService.RecentsCap);
        recents[0].Glyph.Should().Be(glyphs[^1]);
        recents.Should().NotContain(e => e.Glyph == glyphs[0]);
    }

    [Test]
    public async Task Recents_PersistAcrossServiceInstances()
    {
        await _service.RecordRecentAsync("😂");

        // Second instance over the same store — hydrate deterministically.
        using var second = new EmojiCatalogService(
            _settings,
            _personaMock.Object,
            NullLogger<EmojiCatalogService>.Instance);
        await second.EnsureRecentsLoadedForCurrentPersonaAsync();

        second.GetRecents().Should().ContainSingle(e => e.Glyph == "😂");
    }

    [Test]
    public async Task Recents_AreIsolatedPerPersona()
    {
        await _service.RecordRecentAsync("😂");

        _activePersona = _personaB;
        _personaSubject.OnNext(_personaB);

        await _service.RecordRecentAsync("👍");
        var recentsB = _service.GetRecents();
        recentsB.Should().ContainSingle(e => e.Glyph == "👍");

        _activePersona = _personaA;
        _personaSubject.OnNext(_personaA);

        await _service.EnsureRecentsLoadedForCurrentPersonaAsync();
        var recentsA = _service.GetRecents();
        recentsA.Should().ContainSingle(e => e.Glyph == "😂");
    }

    [Test]
    public async Task Recents_IgnoreUnknownStoredGlyphs()
    {
        var key = $"Chat.EmojiRecents.{_personaA.IdentityId.Value:N}";
        _settings.AppSettings[key] = "[\"😂\",\"not-a-real-glyph\"]";

        // The service warms recents at construction, so seed first and hydrate a fresh instance.
        using var fresh = new EmojiCatalogService(
            _settings,
            _personaMock.Object,
            NullLogger<EmojiCatalogService>.Instance);
        await fresh.EnsureRecentsLoadedForCurrentPersonaAsync();

        fresh.GetRecents().Should().ContainSingle(e => e.Glyph == "😂");
    }

    // ---------- Domain guardrail ----------

    [Test]
    public void EveryCatalogGlyph_IsAValidSingleEmoji()
    {
        var all = _service.Categories
            .Where(c => c != "Frequently Used")
            .SelectMany(c => _service.GetCategory(c))
            .ToList();

        all.Should().NotBeEmpty();
        foreach (var entry in all)
        {
            Emoji.Create(entry.Glyph).IsSuccess
                .Should().BeTrue($"glyph '{entry.Name}' must be a single grapheme cluster");
        }
    }

    [Test]
    public void Catalog_HasExpectedBreadth()
    {
        var unicode = _service.Categories
            .Where(c => c != "Frequently Used" && c != "Nerd / Dev")
            .SelectMany(c => _service.GetCategory(c))
            .ToList();
        var nerd = _service.GetCategory("Nerd / Dev");

        unicode.Should().HaveCountGreaterThanOrEqualTo(250);
        nerd.Should().HaveCountGreaterThanOrEqualTo(80);
    }

    // ---------- Test double ----------

    private sealed class InMemorySettingsRepository : IDesktopSettingsRepository
    {
        public Dictionary<string, string> AppSettings { get; } = new(StringComparer.Ordinal);

        public Task<IdentityLaunchSettings?> GetAsync(Guid identityId, CancellationToken ct = default)
            => Task.FromResult<IdentityLaunchSettings?>(null);

        public Task<IReadOnlyList<(PublicIdentityId IdentityId, IdentityLaunchSettings Settings)>> GetAllAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<(PublicIdentityId, IdentityLaunchSettings)>>(Array.Empty<(PublicIdentityId, IdentityLaunchSettings)>());

        public Task SaveAsync(Guid identityId, IdentityLaunchSettings settings, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DeleteAsync(Guid identityId, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<string?> GetAppSettingAsync(string key, CancellationToken ct = default)
            => Task.FromResult(AppSettings.TryGetValue(key, out var value) ? value : null);

        public Task SetAppSettingAsync(string key, string value, CancellationToken ct = default)
        {
            AppSettings[key] = value;
            return Task.CompletedTask;
        }
    }
}
