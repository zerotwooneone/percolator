// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/implementation-plan.md [DESK-17] before modifying this file.

namespace Percolator.Desktop.Tests.Common.Threading;

using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Threading;

/// <summary>
/// Verifies [DESK-17] §5: <see cref="OffUiThread"/> hops onto the <see cref="ThreadPool"/> only when the
/// caller carries the <see cref="AvaloniaSynchronizationContext"/> (UI-thread affinity), and invokes
/// work inline otherwise.
/// </summary>
[TestFixture]
public sealed class OffUiThreadTests
{
    private SynchronizationContext? _previousContext;

    [TearDown]
    public void RestoreSynchronizationContext() =>
        SynchronizationContext.SetSynchronizationContext(_previousContext);

    [Test]
    public async Task RunAsync_HopsOffCallingThread_WhenSynchronizationContextInstalled()
    {
        // AvaloniaHeadlessSetup nulls the sync context; install the Avalonia context explicitly
        // to emulate UI-thread affinity on the runner thread.
        _previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());
        var callerThreadId = Environment.CurrentManagedThreadId;

        OffUiThread.ShouldOffload.Should().BeTrue();

        // Awaiting would post the continuation to the unpumped headless dispatcher, so the
        // result is observed synchronously instead — the task is already running off-thread.
        var workerThreadId = OffUiThread.RunAsync(
            _ => Task.FromResult(Environment.CurrentManagedThreadId)).GetAwaiter().GetResult();

        workerThreadId.Should().NotBe(callerThreadId);
    }

    [Test]
    public async Task RunAsync_ExecutesInline_WhenContextIsNotAvalonia()
    {
        // A non-Avalonia context (e.g. a test runner's pump) does not grant UI affinity.
        _previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        var callerThreadId = Environment.CurrentManagedThreadId;

        var workerThreadId = await OffUiThread.RunAsync(
            _ => Task.FromResult(Environment.CurrentManagedThreadId));

        OffUiThread.ShouldOffload.Should().BeFalse();
        workerThreadId.Should().Be(callerThreadId);
    }

    [Test]
    public async Task RunAsync_ExecutesInline_WhenNoSynchronizationContext()
    {
        _previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        var callerThreadId = Environment.CurrentManagedThreadId;

        var workerThreadId = await OffUiThread.RunAsync(
            _ => Task.FromResult(Environment.CurrentManagedThreadId));

        workerThreadId.Should().Be(callerThreadId);
    }

    [Test]
    public async Task RunCpuAsync_ExecutesInline_OnBackgroundThreadPoolWorker()
    {
        _previousContext = SynchronizationContext.Current;
        var (workerThreadId, computedThreadId) = await Task.Run(async () =>
        {
            SynchronizationContext.SetSynchronizationContext(null);
            var caller = Environment.CurrentManagedThreadId;
            var computed = await OffUiThread.RunCpuAsync(() => Environment.CurrentManagedThreadId);
            return (caller, computed);
        });

        computedThreadId.Should().Be(workerThreadId);
    }

    [Test]
    public async Task RunAsync_PassesCancellationToken_ToWork()
    {
        _previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        using var cts = new CancellationTokenSource();

        var observed = await OffUiThread.RunAsync(t => Task.FromResult(t), cts.Token);

        observed.Should().Be(cts.Token);
    }
}
