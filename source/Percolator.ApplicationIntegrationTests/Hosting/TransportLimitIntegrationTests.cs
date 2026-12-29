namespace Percolator.ApplicationIntegrationTests.Hosting;

using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Percolator.Application.Delivery.Ports;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.Infrastructure.Transport;

/// <summary>
/// S5 — H-1 transport-limit enforcement over real TLS 1.3: a 128-byte
/// <see cref="PeerTransportServerOptions.MaxReceiveMessageSize"/> proves
/// <c>ApplyTransportLimits</c>/<c>ApplyGrpcLimits</c> take effect through
/// Kestrel, not just through options plumbing — a small RPC succeeds while an
/// oversized <c>RegisterMailbox</c> is rejected on the wire.
/// </summary>
[TestFixture]
public sealed class TransportLimitIntegrationTests
{
    [Test]
    public async Task MaxReceiveMessageSize_AllowsSmallRpc_RejectsOversizedRegisterMailbox()
    {
        await using var topology = new TestNetworkTopology();
        await using var relay = await TestRelayServer.StartAsync(
            transportOptions: new PeerTransportServerOptions { MaxReceiveMessageSize = 128 })
            .ConfigureAwait(false);

        var persona = await topology.Persona("Limited").BuildAsync().ConfigureAwait(false);
        using var scope = persona.Services.CreateScope();
        var provisioner = scope.ServiceProvider.GetRequiredService<IRelayMailboxProvisioner>();

        // ProbeRelayIdentity ships a 32-byte nonce — comfortably under the cap.
        var probe = await provisioner.ProbeRelayIdentityAsync(relay.Endpoint).ConfigureAwait(false);
        probe.IsSuccess.Should().BeTrue(
            probe.IsFailure ? probe.Error.Description : null);

        // RegisterMailbox (~200B: owner + device + reg-id + delivery/drain
        // tokens + identity key + PoP + framing) crosses the cap → the server
        // drops it with ResourceExhausted before the method body runs.
        var apply = await persona.ApplyForMailboxAsync(relay.Endpoint, relay.RelaySigningPublicKey)
            .ConfigureAwait(false);
        apply.IsFailure.Should().BeTrue();
        apply.Error!.Code.Should().Be("RELAY_REGISTER_FAILED");
        apply.Error.Description.Should().Contain("ResourceExhausted");
    }
}
