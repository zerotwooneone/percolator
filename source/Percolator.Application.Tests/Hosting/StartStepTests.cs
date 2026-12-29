namespace Percolator.Application.Tests.Hosting;

using System.Net;
using Percolator.Application.Hosting;
using Percolator.Application.Ports;

[TestFixture]
public sealed class StartStepTests
{
    [Test]
    public async Task StartStunResponderStep_StartsPort_AndPushedHandleStopsIt()
    {
        var stun = new RecordingStunPort(new List<string>());
        var context = new RelayLifecycleContext();

        var result = await new StartStunResponderStep(stun).ExecuteAsync(context);

        result.IsSuccess.Should().BeTrue();
        stun.StartCallCount.Should().Be(1);
        context.StartedComponents.Should().HaveCount(1);

        await context.StartedComponents.Pop().StopAsync();
        stun.StopCallCount.Should().Be(1);
    }

    [TestCase(null)]
    [TestCase(0)]
    [TestCase(5001)]
    public async Task StartTransportStep_StartsServerWithVerbatimParameters(int? port)
    {
        var transport = new RecordingTransportServer(new List<string>());
        var bindAddress = IPAddress.Parse("192.168.10.20");
        PortNumber? preferredPort = port is null ? null : new PortNumber(port.Value);
        var context = new RelayLifecycleContext();

        var result = await new StartTransportStep(transport, bindAddress, preferredPort)
            .ExecuteAsync(context);

        result.IsSuccess.Should().BeTrue();
        transport.StartCallCount.Should().Be(1);
        transport.StartedBindAddress.Should().Be(bindAddress);
        transport.StartedPreferredPort.Should().Be(preferredPort);
    }

    [Test]
    public async Task StartTransportStep_PushedHandleStopsTheServer()
    {
        var transport = new RecordingTransportServer(new List<string>());
        var context = new RelayLifecycleContext();
        await new StartTransportStep(transport, IPAddress.Loopback, new PortNumber(0))
            .ExecuteAsync(context);

        context.StartedComponents.Should().HaveCount(1);
        await context.StartedComponents.Pop().StopAsync();

        transport.StopCallCount.Should().Be(1);
    }
}
