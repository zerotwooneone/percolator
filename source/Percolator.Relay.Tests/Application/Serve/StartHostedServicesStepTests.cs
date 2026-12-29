using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Hosting;
using Percolator.Relay.Adapters.Hosting;
using Percolator.Relay.Application.Serve;

namespace Percolator.Relay.Tests.Application.Serve;

[TestFixture]
public sealed class StartHostedServicesStepTests
{
    [Test]
    public async Task ExecuteAsync_StartsHost_AndPushedHandleStopsIt()
    {
        var lifetime = new RecordingHostLifetimePort();
        var context = new RelayLifecycleContext();

        var result = await new StartHostedServicesStep(lifetime).ExecuteAsync(context);

        result.IsSuccess.Should().BeTrue();
        lifetime.StartCallCount.Should().Be(1);
        context.StartedComponents.Should().HaveCount(1);

        await context.StartedComponents.Pop().StopAsync();
        lifetime.StopCallCount.Should().Be(1);
    }

    private sealed class RecordingHostLifetimePort : IHostLifetimePort
    {
        public int StartCallCount { get; private set; }
        public int StopCallCount { get; private set; }

        public Task StartAsync(CancellationToken ct = default)
        {
            StartCallCount++;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            StopCallCount++;
            return Task.CompletedTask;
        }
    }
}
