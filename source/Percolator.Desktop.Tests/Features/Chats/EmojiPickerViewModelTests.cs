// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Domain.Identities;
using R3;

[TestFixture]
public sealed class EmojiPickerViewModelTests
{
    private EmojiCatalogService _catalog = null!;
    private FakeTimeProvider _time = null!;
    private EmojiPickerViewModel _vm = null!;
    private SynchronizationContext? _prevContext;
    private IReadOnlyList<EmojiPickerItemModel> Tiles => _vm.Tiles;
    private IReadOnlyList<EmojiPickerItemModel> Recents => _vm.Recents;

    [SetUp]
    public void SetUp()
    {
        _prevContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new ImmediateSynchronizationContext());

        var personaMock = new Mock<ICurrentPersonaService>();
        personaMock.Setup(p => p.CurrentPersona)
            .Returns(new ActivePersonaModel(PublicIdentityId.New(), "Tester"));
        personaMock.Setup(p => p.CurrentPersonaChanged)
            .Returns(Observable.Empty<ActivePersonaModel?>());

        _catalog = new EmojiCatalogService(
            new InMemorySettingsRepository(),
            personaMock.Object,
            NullLogger<EmojiCatalogService>.Instance);
        _time = new FakeTimeProvider();
        _vm = new EmojiPickerViewModel(_catalog, _time);
    }

    [TearDown]
    public void TearDown()
    {
        _vm.Dispose();
        _catalog.Dispose();
        SynchronizationContext.SetSynchronizationContext(_prevContext);
    }

    [Test]
    public void Ctor_PopulatesTiles_FromFirstCategory()
    {
        Tiles.Should().NotBeEmpty();
        Tiles.Should().OnlyContain(t => t.Entry.Category == _vm.CategoryTabs[0].Name);
        _vm.SelectedIndex.Should().Be(0);
    }

    [Test]
    public void CategoryTabs_ExcludeFrequentlyUsed()
    {
        _vm.CategoryTabs.Should().NotContain(t => t.Name == "Frequently Used");
        _vm.CategoryTabs.Last().Name.Should().Be("Nerd / Dev");
    }

    [Test]
    public void SelectCategory_SwitchesTiles_AndFlagsTab()
    {
        _vm.SelectCategoryCommand.Execute("Activities");

        Tiles.Should().NotBeEmpty();
        Tiles.Should().OnlyContain(t => t.Entry.Category == "Activities");
        _vm.CategoryTabs.Single(t => t.Name == "Activities").IsSelected.Should().BeTrue();
    }

    [Test]
    public void SearchQuery_Debounced_FiltersTiles()
    {
        _vm.SearchQuery = "rocket";
        _time.Advance(TimeSpan.FromMilliseconds(60));

        _vm.IsSearchActive.Should().BeTrue();
        Tiles.Should().NotBeEmpty();
        Tiles.Should().Contain(t => t.Glyph == "🚀");
        _vm.CategoryTabs.All(t => t.IsSelected).Should().BeFalse("search leaves no selected browse tab semantics");
    }

    [Test]
    public void SearchQuery_BeforeDebounce_KeepsBrowseTiles()
    {
        var before = Tiles.Count;
        _vm.SearchQuery = "rocket";
        // No time advance — debounce window not elapsed.
        Tiles.Should().HaveCount(before);
    }

    [Test]
    public async Task PickEmoji_RecordsRecent_AndEmitsGlyph()
    {
        string? picked = null;
        _vm.EmojiPicked += g => picked = g;

        var tile = Tiles[0];
        await _vm.PickEmojiCommand.ExecuteAsync(tile);

        picked.Should().Be(tile.Glyph);
        _vm.HasRecents.Should().BeTrue();
        Recents[0].Glyph.Should().Be(tile.Glyph);
    }

    [Test]
    public async Task PickSelected_PicksHighlightedTile()
    {
        string? picked = null;
        _vm.EmojiPicked += g => picked = g;

        _vm.MoveSelection(1);
        await _vm.PickSelectedCommand.ExecuteAsync(null);

        picked.Should().Be(Tiles[1].Glyph);
    }

    [Test]
    public void MoveSelection_ClipsAtBounds_AndFlagsTile()
    {
        _vm.MoveSelection(-1);
        _vm.SelectedIndex.Should().Be(0);
        Tiles[0].IsSelected.Should().BeTrue();

        _vm.MoveSelection(1);
        _vm.SelectedIndex.Should().Be(1);
        Tiles[1].IsSelected.Should().BeTrue();
        Tiles[0].IsSelected.Should().BeFalse();
    }

    [Test]
    public void Dismiss_RaisesDismissRequested()
    {
        var raised = false;
        _vm.DismissRequested += () => raised = true;

        _vm.DismissCommand.Execute(null);

        raised.Should().BeTrue();
    }

    [Test]
    public void Search_WithNoResults_ShowsEmptyState()
    {
        _vm.SearchQuery = "zzqqxx-nonsense";
        _time.Advance(TimeSpan.FromMilliseconds(60));

        Tiles.Should().BeEmpty();
        _vm.ShowEmptyState.Should().BeTrue();
    }

    private sealed class ImmediateSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);

        public override void Send(SendOrPostCallback d, object? state) => d(state);
    }

    private sealed class InMemorySettingsRepository : Percolator.Desktop.Common.Storage.IDesktopSettingsRepository
    {
        public System.Collections.Generic.Dictionary<string, string> AppSettings { get; } = new(StringComparer.Ordinal);

        public Task<Percolator.Application.Ports.IdentityLaunchSettings?> GetAsync(Guid identityId, CancellationToken ct = default)
            => Task.FromResult<Percolator.Application.Ports.IdentityLaunchSettings?>(null);

        public Task<System.Collections.Generic.IReadOnlyList<(PublicIdentityId IdentityId, Percolator.Application.Ports.IdentityLaunchSettings Settings)>> GetAllAsync(CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<(PublicIdentityId, Percolator.Application.Ports.IdentityLaunchSettings)>>(Array.Empty<(PublicIdentityId, Percolator.Application.Ports.IdentityLaunchSettings)>());

        public Task SaveAsync(Guid identityId, Percolator.Application.Ports.IdentityLaunchSettings settings, CancellationToken ct = default)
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
