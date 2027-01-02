#if WINDOWS
using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Percolator.Application.Invitations;
using Percolator.Application.Ports;
using Percolator.Infrastructure.Transport;
using Percolator.Simulator.Features.Chaos;
using Percolator.Simulator.Features.Logging;
using Percolator.Simulator.Features.RichChatAndProfiles;
using Percolator.Simulator.Features.Scenarios;
using Percolator.Simulator.Features.Scenarios.Model;
using Percolator.Simulator.Features.State;
using Percolator.Simulator.Features.Telemetry;
using Percolator.Simulator.Features.Topology;

namespace Percolator.Simulator.Tests.Scenarios;

/// <summary>
/// Headless end-to-end replay of the shipped scenario JSON DSL. Windows-only: the
/// simulated persona/relay hosts need the net10.0-windows build (SChannel TLS 1.3).
/// Mirrors ScenarioCliRunner's service wiring so CI continuously verifies the DSL.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class ScenarioReplaySmokeTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    [TestCase("02-relayed-stealth-and-chat.json")]
    [TestCase("06-group-chat-and-epochs.json")]
    [TestCase("09-introductions.json")]
    [CancelAfter(300_000)]
    public async Task ShippedScenario_ReplaysEndToEnd(string fileName)
    {
        var path = ResolveScenarioPath(fileName);
        Assert.That(File.Exists(path), Is.True, $"scenario file not found: {path}");

        var scenario = JsonSerializer.Deserialize<ScenarioDocument>(
            await File.ReadAllTextAsync(path), JsonOptions);
        Assert.That(scenario, Is.Not.Null, $"could not deserialize {fileName}");

        await using var provider = BuildProvider();
        var runner = provider.GetRequiredService<ScenarioRunnerService>();

        await Assert.DoesNotThrowAsync(
            () => runner.RunScenarioAsync(scenario!, TestContext.CurrentContext.CancellationToken),
            $"scenario '{scenario!.Name}' ({fileName}) failed during replay");
    }

    private static string ResolveScenarioPath(string fileName)
    {
        // Walk up from the test bin dir until the repo's Percolator.Simulator/Scenarios dir.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "Percolator.Simulator", "Scenarios", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            var sibling = Path.Combine(dir.FullName, "Scenarios", fileName);
            if (File.Exists(sibling) && string.Equals(dir.Name, "Percolator.Simulator", StringComparison.Ordinal))
            {
                return sibling;
            }

            dir = dir.Parent;
        }

        return Path.Combine(AppContext.BaseDirectory, fileName);
    }

    private static ServiceProvider BuildProvider()
    {
        var logEngine = new MultiSinkLogEngine();
        var services = new ServiceCollection();
        services.AddSingleton<ISimulatorLogSink>(logEngine);
        services.AddLogging(lb =>
        {
            lb.SetMinimumLevel(LogLevel.Trace);
            lb.AddProvider(new NodeScopedLoggerProvider("TEST", SimulatedNodeId.CreateNew(), logEngine));
        });

        services.AddSingleton<PortReservationService>();
        services.AddSingleton<IPortReservationService>(sp => sp.GetRequiredService<PortReservationService>());
        services.AddSingleton<ISimulatedPortReservationService>(sp => sp.GetRequiredService<PortReservationService>());
        services.AddSingleton<IPeerInvitationCodec, PeerInvitationCodec>();
        services.AddSingleton<IVirtualClockStateService, VirtualClockStateService>();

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

        services.AddSingleton<ScenarioRunnerService>();

        return services.BuildServiceProvider();
    }
}
#endif
