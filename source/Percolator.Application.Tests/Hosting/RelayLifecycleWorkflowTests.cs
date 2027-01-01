namespace Percolator.Application.Tests.Hosting;

using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Application.Hosting;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public sealed class RelayLifecycleWorkflowTests
{
    private static IdentityKey Key(byte seed)
    {
        var bytes = new byte[32];
        bytes[0] = seed;
        return IdentityKey.FromSpan(bytes);
    }

    [Test]
    public async Task RunAsync_ExecutesStepsInComposedOrder()
    {
        var log = new List<string>();
        var relayKey = Key(0x01);
        var relayId = RelayRegistration.DeriveRelayIdentityId(relayKey);
        var migrator = new RecordingMigrator(log);
        var keys = new RecordingSigningKeyProvider(relayId, relayKey, log);
        var secretParams = new RecordingServerSecretParamsProvider(log);
        var stun = new RecordingStunPort(log);
        var transport = new RecordingTransportServer(log);

        IRelayLifecycleStep[] steps =
        [
            new ApplyMigrationsStep(migrator),
            new RecordingComponentStep("hosted-services", log),
            new ResolveRelayIdentityStep(keys, secretParams, relayId, new RelayIdentityPin.Unpinned()),
            new StartStunResponderStep(stun),
            new StartTransportStep(transport, IPAddress.Loopback, null),
        ];

        var context = new RelayLifecycleContext();
        var result = await new RelayStartupWorkflow(steps, NullLogger<RelayStartupWorkflow>.Instance).RunAsync(context);

        result.IsSuccess.Should().BeTrue();
        log.Should().Equal(
            "migrate",
            "start:hosted-services",
            "identity:lookup",
            "params:load",
            "stun:start",
            "transport:start");
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    public async Task RunAsync_WhenStepFails_RollsBackStartedComponentsInReverse(int failingIndex)
    {
        var log = new List<string>();
        var steps = Enumerable.Range(0, 5)
            .Select(i => (IRelayLifecycleStep)new RecordingComponentStep(
                $"step-{i}",
                log,
                i == failingIndex
                    ? DomainResult.Failure(new DomainError("BREAK", "injected failure"))
                    : null))
            .ToArray();

        var context = new RelayLifecycleContext();
        var result = await new RelayStartupWorkflow(steps, NullLogger<RelayStartupWorkflow>.Instance).RunAsync(context);

        result.IsFailure.Should().BeTrue();
        // Step error codes propagate unchanged so hosts can map them to exit codes.
        result.Error.Code.Should().Be("BREAK");

        var expected = new List<string>();
        for (var i = 0; i <= failingIndex; i++)
        {
            expected.Add($"start:step-{i}");
        }

        for (var i = failingIndex - 1; i >= 0; i--)
        {
            expected.Add($"stop:step-{i}");
        }

        log.Should().Equal(expected);
        context.StartedComponents.Should().BeEmpty();
    }

    [Test]
    public async Task RunAsync_WhenCancelled_PropagatesOperationCancelledCodeAndRollsBack()
    {
        var log = new List<string>();
        IRelayLifecycleStep[] steps =
        [
            new RecordingComponentStep("first", log),
            new CancellingStep("cancel"),
        ];

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var context = new RelayLifecycleContext();
        var result = await new RelayStartupWorkflow(steps, NullLogger<RelayStartupWorkflow>.Instance)
            .RunAsync(context, cts.Token);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayLifecycleErrorCodes.OperationCancelled);
        log.Should().Equal("start:first", "stop:first");
    }

    [Test]
    public async Task RunAsync_WhenStepThrows_RollsBackAndReturnsStartupFailed()
    {
        var log = new List<string>();
        IRelayLifecycleStep[] steps =
        [
            new RecordingComponentStep("first", log),
            new ThrowingStep("boom", log),
            new RecordingComponentStep("never", log),
        ];

        var context = new RelayLifecycleContext();
        var result = await new RelayStartupWorkflow(steps, NullLogger<RelayStartupWorkflow>.Instance).RunAsync(context);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayLifecycleErrorCodes.StartupFailed);
        log.Should().Equal("start:first", "throw:boom", "stop:first");
    }

    [Test]
    public async Task RunAsync_WhenStepFailsWithCancelledToken_RollbackStillStopsStartedComponents()
    {
        var log = new List<string>();
        var context = new RelayLifecycleContext();
        context.StartedComponents.Push(new CancellationHonoringHandle("already", log));
        IRelayLifecycleStep[] steps = [new ThrowingStep("boom", log)];
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await new RelayStartupWorkflow(steps, NullLogger<RelayStartupWorkflow>.Instance)
            .RunAsync(context, cts.Token);

        result.IsFailure.Should().BeTrue();
        log.Should().Equal(new[] { "throw:boom", "stop:already" },
            "rollback must not reuse the caller's cancelled token — started handles still stop");
        context.StartedComponents.Should().BeEmpty();
    }

    [Test]
    public async Task RunAsync_WhenApplyMigrationsStepOmitted_MigratorIsNeverInvoked()
    {
        // SkipMigrations is expressed by the composition omitting the step —
        // the migrator must observe zero invocations.
        var log = new List<string>();
        var migrator = new RecordingMigrator(log);
        IRelayLifecycleStep[] steps = [new RecordingComponentStep("transport", log)];

        var result = await new RelayStartupWorkflow(steps, NullLogger<RelayStartupWorkflow>.Instance).RunAsync(new RelayLifecycleContext());

        result.IsSuccess.Should().BeTrue();
        migrator.CallCount.Should().Be(0);
    }

    [Test]
    public async Task ApplyMigrationsStep_InvokesMigrateExactlyOnce()
    {
        var migrator = new RecordingMigrator(new List<string>());
        var context = new RelayLifecycleContext();

        var result = await new ApplyMigrationsStep(migrator).ExecuteAsync(context);

        result.IsSuccess.Should().BeTrue();
        migrator.CallCount.Should().Be(1);
        context.StartedComponents.Should().BeEmpty();
    }

    [Test]
    public async Task Shutdown_StopsComponentsInReverseOrder()
    {
        var log = new List<string>();
        var context = new RelayLifecycleContext();
        context.StartedComponents.Push(new RecordingHandle("a", log));
        context.StartedComponents.Push(new RecordingHandle("b", log));
        context.StartedComponents.Push(new RecordingHandle("c", log));

        await new RelayShutdownWorkflow(NullLogger<RelayShutdownWorkflow>.Instance).RunAsync(context);

        log.Should().Equal("stop:c", "stop:b", "stop:a");
        context.StartedComponents.Should().BeEmpty();
    }

    [Test]
    public async Task Shutdown_WhenHandleThrows_ContinuesRemainingTeardown()
    {
        var log = new List<string>();
        var context = new RelayLifecycleContext();
        context.StartedComponents.Push(new RecordingHandle("a", log));
        context.StartedComponents.Push(new ThrowingHandle("b", log));
        context.StartedComponents.Push(new RecordingHandle("c", log));

        await new RelayShutdownWorkflow(NullLogger<RelayShutdownWorkflow>.Instance).RunAsync(context);

        log.Should().Equal("stop:c", "stop:b", "stop:a");
        context.StartedComponents.Should().BeEmpty();
    }
}
