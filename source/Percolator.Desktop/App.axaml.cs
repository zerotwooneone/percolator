// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Session;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Startup.ViewModels;
using Percolator.Desktop.Features.Startup.Views;
using Percolator.Domain.Common;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport;
using R3;

namespace Percolator.Desktop;

public partial class App : Avalonia.Application
{
    private IHost? _host;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // R3 Global unhandled exception handler to prevent silent reactive crashes
        ObservableSystem.RegisterUnhandledExceptionHandler(ex =>
        {
            Console.Error.WriteLine($"[R3 Unhandled Exception] {ex}");
        });

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Console.Error.WriteLine($"[AppDomain Unhandled Exception] {e.ExceptionObject}");
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Console.Error.WriteLine($"[TaskScheduler Unobserved Exception] {e.Exception}");
            e.SetObserved();
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Stage 1 bootstrap container: vault unlock infrastructure + presentation coordinators only.
        // Zero DbContexts, repositories, or network listeners exist pre-unlock
        // ([DEP-DESKTOP-TWO-STAGE-CONTAINER-LIFECYCLE], [DEP-DESKTOP-PRE-ACTIVATION-STEALTH]).
        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) =>
            {
                // Vault unlock stack: header storage, Argon2id envelope packer, canary probe,
                // duress wipe handler, IDatabaseUnlockCoordinator (AddBootstrapInfrastructure
                // also initializes SQLitePCL.Batteries_V2).
                services.AddBootstrapInfrastructure();

                services.AddSingleton<IDateTimeProvider>(SystemDateTimeProvider.Instance);
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton<INativeCryptoProbe, NativeCryptoProbe>();
                services.AddSingleton<IDialogService, DialogService>();
                services.AddSingleton<ILauncherService, LauncherService>();
                services.AddSingleton<IPlatformNotificationBridge, PlatformNotificationBridge>();
                services.AddSingleton<IWindowManager, WindowManager>();
                services.AddSingleton<IWindowHandoffCoordinator, WindowHandoffCoordinator>();

                // DESK-03: persona gate services. Identity keypairs are created here but only
                // persist inside the authenticated Stage 2 vault — including the decoy session.
                // The persona/exchange facades, settings repository, and gate/dialog VMs moved
                // into the session container (CTX-03, AddDesktopSessionServices).
                services.AddSingleton<ICryptoEngine>(_ => new SignalCryptoEngine(new CryptographyOptions()));
                services.AddSingleton<IPortReservationService, PortReservationService>();
                services.AddSingleton<IIdenticonGenerator, IdenticonGenerator>();
                services.AddSingleton<IClipboardService, AvaloniaClipboardService>();
                services.AddSingleton<IToastService, AvaloniaToastService>();
                services.AddSingleton<IFilePickerService, AvaloniaFilePickerService>();
                services.AddSingleton<IImageDownscalerService, ImageDownscalerService>();

                // CTX-02: Stage-2 session composition is executable-owned. The coordinator
                // resolves this factory and gets the session back — no Infra-side host factory.
                services.AddSingleton<Application.Ports.ISessionHostFactory, DesktopStage2SessionFactory>();

                // Child-VM factories injected into StartupHostViewModel ([VM-004], [VM-009]).
                // The IdentityGate factory is gone — NavigateToGateAsync resolves the gate VM
                // from session.Services at the composition seam (CTX-03).
                services.AddSingleton<Func<VaultSetupViewModel>>(sp => sp.GetRequiredService<VaultSetupViewModel>);
                services.AddSingleton<Func<VaultUnlockViewModel>>(sp => sp.GetRequiredService<VaultUnlockViewModel>);
                services.AddSingleton<Func<StartupHostViewModel>>(sp => sp.GetRequiredService<StartupHostViewModel>);

                services.AddTransient<StartupHostViewModel>();
                services.AddTransient<VaultSetupViewModel>();
                services.AddTransient<VaultUnlockViewModel>();
            })
            .Build();

        _host.Start();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // DESK-02: boot into the unified 480×600 startup frame (vault gate).
            // The Stage 2 authenticated host and MainWindow launch only after unlock +
            // persona confirmation ([INV-DESKTOP-TWO-STAGE-HANDOFF]).
            desktop.MainWindow = new StartupWindow(_host.Services.GetRequiredService<StartupHostViewModel>());

            desktop.Exit += async (_, _) =>
            {
                if (_host != null)
                {
                    await _host.StopAsync();
                    _host.Dispose();
                }
            };
        }

        ResolveTrayMenuItems();

        var handoff = _host.Services.GetRequiredService<IWindowHandoffCoordinator>();
        handoff.IsSessionUnlocked
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(unlocked =>
            {
                if (_trayLockItem is not null)
                {
                    _trayLockItem.IsEnabled = unlocked;
                }

                if (_trayMinimizeItem is not null)
                {
                    _trayMinimizeItem.IsEnabled = unlocked;
                }
            })
            .AddTo(ref _traySubscription);

        base.OnFrameworkInitializationCompleted();
    }

    private R3.DisposableBag _traySubscription;
    private NativeMenuItem? _trayLockItem;
    private NativeMenuItem? _trayMinimizeItem;

    // NativeMenuItem is not a Control — x:Name fields aren't generated; the items are
    // matched by header text declared in App.axaml.
    private void ResolveTrayMenuItems()
    {
        var items = TrayIcon.GetIcons(this)
            ?.FirstOrDefault()?.Menu
            ?.OfType<NativeMenuItem>()
            .ToList() ?? new List<NativeMenuItem>();
        _trayLockItem = items.FirstOrDefault(i => i.Header == "Lock Session (Stealth)");
        _trayMinimizeItem = items.FirstOrDefault(i => i.Header == "Minimize to tray on close");
        if (_trayLockItem is not null)
        {
            _trayLockItem.IsEnabled = false;
        }

        if (_trayMinimizeItem is not null)
        {
            _trayMinimizeItem.IsEnabled = false;
        }
    }

    private IDesktopSettingsRepository? GetSessionSettingsRepository() =>
        (_host?.Services.GetService<IWindowHandoffCoordinator>() as WindowHandoffCoordinator)
            ?.ActiveSession?.Services.GetService<IDesktopSettingsRepository>();

    private void OnTrayMenuNeedsUpdate(object? sender, EventArgs e)
    {
        _ = RefreshTrayMenuAsync();
    }

    private async Task RefreshTrayMenuAsync()
    {
        var unlocked = (_host?.Services.GetService<IWindowHandoffCoordinator>())
            ?.IsSessionUnlocked.CurrentValue == true;
        if (_trayLockItem is not null)
        {
            _trayLockItem.IsEnabled = unlocked;
        }

        if (_trayMinimizeItem is not null)
        {
            _trayMinimizeItem.IsEnabled = unlocked;
        }

        var settings = GetSessionSettingsRepository();
        if (settings is not null && _trayMinimizeItem is not null)
        {
            try
            {
                var value = await settings
                    .GetAppSettingAsync(VaultSettingKeys.MinimizeToTray)
                    .ConfigureAwait(true);
                _trayMinimizeItem.IsChecked = value == VaultSettingKeys.FlagSetValue;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[Tray] minimize-to-tray read failed: {ex}");
            }
        }
    }

    private void OnTrayOpenClicked(object? sender, EventArgs e)
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            && desktop.MainWindow is { } window)
        {
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
        }
    }

    private async void OnTrayLockClicked(object? sender, EventArgs e)
    {
        var coordinator = _host?.Services.GetService<IWindowHandoffCoordinator>();
        if (coordinator is null)
        {
            return;
        }

        try
        {
            await coordinator.LockSessionAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Tray] lock session failed: {ex}");
        }
    }

    private async void OnTrayMinimizeToggled(object? sender, EventArgs e)
    {
        if (_trayMinimizeItem is null)
        {
            return;
        }

        var settings = GetSessionSettingsRepository();
        if (settings is null)
        {
            // No live vault session — the vault is the sole store; revert the toggle.
            _trayMinimizeItem.IsChecked = false;
            return;
        }

        try
        {
            await settings
                .SetAppSettingAsync(
                    VaultSettingKeys.MinimizeToTray,
                    _trayMinimizeItem.IsChecked ? VaultSettingKeys.FlagSetValue : "0")
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Tray] minimize-to-tray write failed: {ex}");
        }
    }

    private async void OnTrayExitClicked(object? sender, EventArgs e)
    {
        var coordinator = _host?.Services.GetService<IWindowHandoffCoordinator>();
        if (coordinator?.IsSessionUnlocked.CurrentValue == true)
        {
            try
            {
                await coordinator.LockSessionAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[Tray] pre-exit lock failed: {ex}");
            }
        }

        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }
}
