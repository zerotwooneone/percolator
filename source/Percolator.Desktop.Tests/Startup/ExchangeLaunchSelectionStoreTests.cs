// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Startup.Services;

namespace Percolator.Desktop.Tests.Startup;

[TestFixture]
public sealed class ExchangeLaunchSelectionStoreTests
{
    private Mock<IDesktopSettingsRepository> _settings = null!;
    private ExchangeLaunchSelectionStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _settings = new Mock<IDesktopSettingsRepository>(MockBehavior.Strict);
        _store = new ExchangeLaunchSelectionStore(
            _settings.Object, NullLogger<ExchangeLaunchSelectionStore>.Instance);
    }

    [Test]
    public async Task LoadAsync_MissingValue_ReturnsEmptySet()
    {
        _settings
            .Setup(s => s.GetAppSettingAsync(VaultSettingKeys.SelectedExchangeIds, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        var result = await _store.LoadAsync();

        result.Should().BeEmpty();
    }

    [Test]
    public async Task LoadAsync_CorruptJson_ReturnsEmptySet()
    {
        _settings
            .Setup(s => s.GetAppSettingAsync(VaultSettingKeys.SelectedExchangeIds, It.IsAny<CancellationToken>()))
            .ReturnsAsync("{not json");

        var result = await _store.LoadAsync();

        result.Should().BeEmpty("a corrupt persisted value must degrade to no selection, not throw");
    }

    [Test]
    public async Task LoadAsync_ValidJson_ReturnsIds()
    {
        var id = Guid.NewGuid();
        _settings
            .Setup(s => s.GetAppSettingAsync(VaultSettingKeys.SelectedExchangeIds, It.IsAny<CancellationToken>()))
            .ReturnsAsync($"[\"{id}\"]");

        var result = await _store.LoadAsync();

        result.Should().BeEquivalentTo(new[] { id });
    }

    [Test]
    public async Task SaveAsync_SerializesIdsToSelectionKey()
    {
        var id = Guid.NewGuid();
        _settings
            .Setup(s => s.SetAppSettingAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await _store.SaveAsync(new[] { id });

        _settings.Verify(
            s => s.SetAppSettingAsync(
                VaultSettingKeys.SelectedExchangeIds,
                It.Is<string>(json => json.Contains(id.ToString())),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
