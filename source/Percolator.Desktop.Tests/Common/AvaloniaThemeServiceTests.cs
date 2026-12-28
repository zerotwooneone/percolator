// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Common;

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;

[TestFixture]
public sealed class AvaloniaThemeServiceTests
{
    private Mock<IDesktopSettingsRepository> _settingsMock = null!;

    [SetUp]
    public void SetUp()
    {
        _settingsMock = new Mock<IDesktopSettingsRepository>();
    }

    [Test]
    public async Task SetThemeAsync_AppliesThemeAndPersistsKey()
    {
        using var sut = CreateSut();

        var persisted = await sut.SetThemeAsync(AppTheme.Light);

        persisted.Should().BeTrue();
        sut.Current.CurrentValue.Should().Be(AppTheme.Light);
        _settingsMock.Verify(
            r => r.SetAppSettingAsync(VaultSettingKeys.Theme, "Light", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task SetThemeAsync_WhenPersistenceFails_StillAppliesAndDoesNotThrow()
    {
        _settingsMock
            .Setup(r => r.SetAppSettingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("vault unavailable"));
        using var sut = CreateSut();

        var persisted = await sut.SetThemeAsync(AppTheme.HighContrast);

        persisted.Should().BeFalse("the theme applied in-memory but the persist failed");
        sut.Current.CurrentValue.Should().Be(AppTheme.HighContrast);
    }

    [Test]
    public async Task RestoreAsync_MapsPersistedNameToTheme()
    {
        _settingsMock
            .Setup(r => r.GetAppSettingAsync(VaultSettingKeys.Theme, It.IsAny<CancellationToken>()))
            .ReturnsAsync("HighContrast");
        using var sut = CreateSut();

        await sut.RestoreAsync();

        sut.Current.CurrentValue.Should().Be(AppTheme.HighContrast);
    }

    [Test]
    public async Task RestoreAsync_WhenMissingOrUnknown_FallsBackToDark()
    {
        _settingsMock
            .Setup(r => r.GetAppSettingAsync(VaultSettingKeys.Theme, It.IsAny<CancellationToken>()))
            .ReturnsAsync("not-a-theme");
        using var sut = CreateSut();
        await sut.SetThemeAsync(AppTheme.Light); // start non-Dark so the fallback is observable

        await sut.RestoreAsync();

        sut.Current.CurrentValue.Should().Be(AppTheme.Dark);
    }

    private AvaloniaThemeService CreateSut() =>
        new(_settingsMock.Object, NullLogger<AvaloniaThemeService>.Instance);
}
