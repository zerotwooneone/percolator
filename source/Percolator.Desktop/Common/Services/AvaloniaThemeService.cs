// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Styling;
using FluentAvalonia.Styling;
using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Storage;
using R3;

public sealed class AvaloniaThemeService : IThemeService
{
    private readonly IDesktopSettingsRepository _settings;
    private readonly ILogger<AvaloniaThemeService> _logger;
    private readonly ReactiveProperty<AppTheme> _current = new(AppTheme.Dark);
    private bool _disposed;

    public AvaloniaThemeService(
        IDesktopSettingsRepository settings,
        ILogger<AvaloniaThemeService> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public ReadOnlyReactiveProperty<AppTheme> Current => _current;

    public async Task<bool> SetThemeAsync(AppTheme theme, CancellationToken ct = default)
    {
        Apply(theme);
        try
        {
            await _settings.SetAppSettingAsync(VaultSettingKeys.Theme, theme.ToString(), ct)
                .ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist theme selection {Theme}", theme);
            return false;
        }
    }

    public async Task RestoreAsync(CancellationToken ct = default)
    {
        string? raw = null;
        try
        {
            raw = await _settings.GetAppSettingAsync(VaultSettingKeys.Theme, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read persisted theme; falling back to Dark");
        }

        Apply(Enum.TryParse<AppTheme>(raw, ignoreCase: true, out var theme) ? theme : AppTheme.Dark);
    }

    private void Apply(AppTheme theme)
    {
        if (_disposed) return;

        var variant = theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.HighContrast => FluentAvaloniaTheme.HighContrastTheme,
            _ => ThemeVariant.Dark,
        };

        if (Avalonia.Application.Current is { } app)
        {
            app.RequestedThemeVariant = variant;
        }

        _current.Value = theme;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _current.Dispose();
    }
}
