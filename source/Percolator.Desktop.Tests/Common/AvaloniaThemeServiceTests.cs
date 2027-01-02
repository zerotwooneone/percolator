// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Common;

using Avalonia;
using Avalonia.Headless;
using Avalonia.Styling;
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
    // Shared per-assembly session (single dispatcher thread) — see HeadlessTestAppBuilder.
    // SetThemeAsync/RestoreAsync marshal unconditionally to Dispatcher.UIThread.InvokeAsync
    // when off-UI; running these on the runner thread deadlocks because nothing pumps the
    // session queue outside a dispatch. On the session thread CheckAccess is true, so
    // ApplyCore runs inline.
    private static HeadlessUnitTestSession Session => HeadlessUnitTestSession
        .GetOrStartForAssembly(typeof(HeadlessTestAppBuilder).Assembly);

    private Mock<IDesktopSettingsRepository> _settingsMock = null!;
    private ThemeVariant? _previousTheme;

    [SetUp]
    public async Task SetUp()
    {
        _settingsMock = new Mock<IDesktopSettingsRepository>();
        // RequestedThemeVariant is shared mutable state under PerAssembly isolation —
        // capture it so TearDown can restore whatever other fixtures left behind.
        _previousTheme = await Session.Dispatch(
            () => Application.Current?.RequestedThemeVariant, CancellationToken.None);
    }

    [TearDown]
    public async Task TearDown()
    {
        await Session.Dispatch(() =>
        {
            if (Application.Current is { } app)
            {
                app.RequestedThemeVariant = _previousTheme;
            }
        }, CancellationToken.None);
    }

    [Test]
    public async Task SetThemeAsync_AppliesThemeAndPersistsKey()
    {
        await Session.Dispatch(async () =>
        {
            using var sut = CreateSut();

            var persisted = await sut.SetThemeAsync(AppTheme.Light);

            persisted.Should().BeTrue();
            sut.Current.CurrentValue.Should().Be(AppTheme.Light);
            _settingsMock.Verify(
                r => r.SetAppSettingAsync(VaultSettingKeys.Theme, "Light", It.IsAny<CancellationToken>()),
                Times.Once);
            return 0;
        }, CancellationToken.None);
    }

    [Test]
    public async Task SetThemeAsync_WhenPersistenceFails_StillAppliesAndDoesNotThrow()
    {
        _settingsMock
            .Setup(r => r.SetAppSettingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("vault unavailable"));
        await Session.Dispatch(async () =>
        {
            using var sut = CreateSut();

            var persisted = await sut.SetThemeAsync(AppTheme.HighContrast);

            persisted.Should().BeFalse("the theme applied in-memory but the persist failed");
            sut.Current.CurrentValue.Should().Be(AppTheme.HighContrast);
            return 0;
        }, CancellationToken.None);
    }

    [Test]
    public async Task RestoreAsync_MapsPersistedNameToTheme()
    {
        _settingsMock
            .Setup(r => r.GetAppSettingAsync(VaultSettingKeys.Theme, It.IsAny<CancellationToken>()))
            .ReturnsAsync("HighContrast");
        await Session.Dispatch(async () =>
        {
            using var sut = CreateSut();

            await sut.RestoreAsync();

            sut.Current.CurrentValue.Should().Be(AppTheme.HighContrast);
            return 0;
        }, CancellationToken.None);
    }

    [Test]
    public async Task RestoreAsync_WhenMissingOrUnknown_FallsBackToDark()
    {
        _settingsMock
            .Setup(r => r.GetAppSettingAsync(VaultSettingKeys.Theme, It.IsAny<CancellationToken>()))
            .ReturnsAsync("not-a-theme");
        await Session.Dispatch(async () =>
        {
            using var sut = CreateSut();
            await sut.SetThemeAsync(AppTheme.Light); // start non-Dark so the fallback is observable

            await sut.RestoreAsync();

            sut.Current.CurrentValue.Should().Be(AppTheme.Dark);
            return 0;
        }, CancellationToken.None);
    }

    private AvaloniaThemeService CreateSut() =>
        new(_settingsMock.Object, NullLogger<AvaloniaThemeService>.Instance);
}
