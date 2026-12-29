namespace Percolator.Infrastructure.Tests.Transport;

using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Hosting;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Transport;

[TestFixture]
public sealed class StunResponderAdapterTests
{
    [Test]
    public async Task StartStopAsync_DelegateToService_AndSurfaceBoundEndpoint()
    {
        var policy = new RelayHostingPolicy(enabledFeatures: RelayFeatureFlags.DefaultCore | RelayFeatureFlags.SwarmTracker);
        var policyHolder = new RelayHostingPolicyHolder(policy);
        var options = new UdpStunResponderOptions { BindAddress = IPAddress.Loopback, Port = 0 };
        await using var service = new UdpStunResponderService(policyHolder, options, new SystemDateTimeProvider());
        IStunResponderPort adapter = new StunResponderAdapter(service);

        // No listener yet — the port surfaces nothing
        adapter.BoundEndpoint.Should().BeNull();

        await adapter.StartAsync(CancellationToken.None);

        // Delegation: the underlying service's listener is actually up
        service.IsRunning.Should().BeTrue();
        adapter.BoundEndpoint.Should().Be(service.BoundEndpoint);
        adapter.BoundEndpoint!.Port.Should().BeGreaterThan(0);
        adapter.BoundEndpoint.Address.Should().Be(IPAddress.Loopback);

        await adapter.StopAsync(CancellationToken.None);

        service.IsRunning.Should().BeFalse();
        adapter.BoundEndpoint.Should().BeNull();
    }
}
