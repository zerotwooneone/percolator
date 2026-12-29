using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Percolator.Relay.Adapters.Hosting;

namespace Percolator.Relay.Tests.Adapters.Hosting;

[TestFixture]
public sealed class GenericHostLifetimeAdapterTests
{
    [Test]
    public async Task StartAndStop_ForwardToTheWrappedHostVerbatim()
    {
        var host = new RecordingHost();
        var adapter = new GenericHostLifetimeAdapter(host);

        await adapter.StartAsync();
        host.StartCallCount.Should().Be(1);

        await adapter.StopAsync();
        host.StopCallCount.Should().Be(1);
    }

    private sealed class RecordingHost : IHost
    {
        public int StartCallCount { get; private set; }
        public int StopCallCount { get; private set; }
        public IServiceProvider Services => NullServiceProvider.Instance;

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            StartCallCount++;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCallCount++;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }

        private sealed class NullServiceProvider : IServiceProvider
        {
            public static readonly NullServiceProvider Instance = new();
            public object? GetService(Type serviceType) => null;
        }
    }
}
