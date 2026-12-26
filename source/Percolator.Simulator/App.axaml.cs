namespace Percolator.Simulator;

using System;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Application.Invitations;
using Percolator.Application.Ports;
using Percolator.Common.Windowing;
using Percolator.Infrastructure.Transport;
using Percolator.Simulator.Features.Chaos;
using Percolator.Simulator.Features.Dialogs;
using Percolator.Simulator.Features.Logging;
using Percolator.Simulator.Features.RichChatAndProfiles;
using Percolator.Simulator.Features.Shell;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Telemetry;
using Percolator.Simulator.Features.TelemetryDock;
using Percolator.Simulator.Features.TopBar;
using Percolator.Simulator.Features.Topology;
using Percolator.Simulator.Features.TopologyRail;
using Percolator.Simulator.Platform;
using R3;

public partial class App : Avalonia.Application
{
    private ServiceProvider? _services;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        ObservableSystem.RegisterUnhandledExceptionHandler(ex =>
        {
            Console.Error.WriteLine($"[R3 Unhandled Exception] {ex}");
        });

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Console.Error.WriteLine($"[AppDomain Unhandled Exception] {e.ExceptionObject}");
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();

        // 1. TimeProvider singleton per [VM-007]
        services.AddSingleton(TimeProvider.System);

        // 2. Logging Engine
        var logEngine = new MultiSinkLogEngine();
        services.AddSingleton<ISimulatorLogSink>(logEngine);
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Trace);
            builder.AddProvider(new NodeScopedLoggerProvider("App", SimulatedNodeId.CreateNew(), logEngine));
        });

        // 3. Platform Services
        services.AddSingleton<ISimulatorDialogService, AvaloniaSimulatorDialogService>();
        services.AddSingleton<ISimulatorClipboardService, AvaloniaSimulatorClipboardService>();
        services.AddSingleton<ISimulatorFilePickerService, AvaloniaSimulatorFilePickerService>();
        services.AddSingleton<IWindowManager, WindowManager>();

        // 4. Infrastructure Ports & Clocks
        services.AddSingleton<PortReservationService>();
        services.AddSingleton<IPortReservationService>(sp => sp.GetRequiredService<PortReservationService>());
        services.AddSingleton<ISimulatedPortReservationService>(sp => sp.GetRequiredService<PortReservationService>());
        services.AddSingleton<IPeerInvitationCodec, PeerInvitationCodec>();
        services.AddSingleton<IVirtualClockStateService, VirtualClockStateService>();

        // 5. Free-Threaded UI State Services per [UISS-001]-[UISS-010]
        services.AddSingleton(sp => new SimulatorNetworkControlStateService(sp.GetRequiredService<IVirtualClockStateService>()));
        services.AddSingleton<ISimulatorNetworkControlStateService>(sp => sp.GetRequiredService<SimulatorNetworkControlStateService>());
        services.AddSingleton<INetworkControlPolicyProvider>(sp => sp.GetRequiredService<SimulatorNetworkControlStateService>());

        services.AddSingleton<ProtocolTelemetryStateService>();
        services.AddSingleton<IProtocolTelemetryStateService>(sp => sp.GetRequiredService<ProtocolTelemetryStateService>());
        services.AddSingleton<IProtocolTelemetrySink>(sp => sp.GetRequiredService<ProtocolTelemetryStateService>());

        services.AddSingleton<NotificationToastStateService>();
        services.AddSingleton<INotificationToastStateService>(sp => sp.GetRequiredService<NotificationToastStateService>());

        services.AddSingleton<ISimulatedNodeFactory, SimulatedNodeFactory>();
        services.AddSingleton<ISimulatorTopologyStateService>(sp => new SimulatorTopologyStateService(
            sp.GetRequiredService<ISimulatedNodeFactory>(),
            sp.GetRequiredService<IPortReservationService>(),
            sp.GetRequiredService<ISimulatorLogSink>()));

        // Scenario Presets
        services.AddSingleton<Percolator.Simulator.Features.Scenarios.Presets.ISimulatorPresetRunner, Percolator.Simulator.Features.Scenarios.Presets.SimulatorPresetRunner>();

        // 6. ViewModels & Window
        services.AddTransient<TopBarViewModel>();
        services.AddTransient<TopologyRailViewModel>();
        services.AddTransient<TelemetryDockViewModel>();
        services.AddTransient<AddExchangeDialogViewModel>();
        services.AddTransient<AddPersonaDialogViewModel>();
        services.AddTransient<ShareInvitationDialogViewModel>();
        services.AddTransient<ConnectToPeerDialogViewModel>();
        services.AddTransient<NewGroupDialogViewModel>();
        services.AddTransient<LinkExchangeDialogViewModel>();
        services.AddTransient<MainWindowViewModel>();
        services.AddTransient<MainWindow>();

        _services = services.BuildServiceProvider();

        logEngine.Log(new SimulatorLogEntry(
            DateTimeOffset.UtcNow,
            LogLevel.Information,
            "Simulator",
            null,
            "Lifecycle",
            "Percolator Simulator initialized."));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = _services.GetRequiredService<MainWindow>();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
