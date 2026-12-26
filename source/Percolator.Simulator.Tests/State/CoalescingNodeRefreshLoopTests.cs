using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Simulator.Features.State;

namespace Percolator.Simulator.Tests.State;

[TestFixture]
public class CoalescingNodeRefreshLoopTests
{
    [Test]
    public async Task CoalescingRefresh_BurstOfSignals_CollapsesToAtMostTwoExecutionsAndCancelsOnRemove()
    {
        var executions = 0;
        var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var loop = new SimulatorTopologyStateService.CoalescingNodeRefreshLoop(
            async ct =>
            {
                var n = Interlocked.Increment(ref executions);
                if (n == 1)
                {
                    firstStarted.TrySetResult(true);
                    await releaseFirst.Task;
                }
                else if (n == 2)
                {
                    secondCompleted.TrySetResult(true);
                }
            },
            ex => Assert.Fail($"refresh failed: {ex}"));

        // One in-flight refresh...
        loop.RequestRefresh();
        await firstStarted.Task;

        // ...plus a burst of signals that must collapse into exactly one queued wake-up.
        for (var i = 0; i < 50; i++)
        {
            loop.RequestRefresh();
        }
        releaseFirst.SetResult(true);

        await secondCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        executions.Should().Be(2, "the bounded drop-write channel coalesces the burst into one trailing refresh");

        // Disposal (node removal) cancels the loop: subsequent signals are dropped.
        loop.Dispose();
        loop.RequestRefresh();
        await loop.Completion;
        executions.Should().Be(2);
    }
}
