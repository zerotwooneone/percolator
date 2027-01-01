namespace Percolator.ApplicationIntegrationTests.Harness;

using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Application.Hosting;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Identities;

/// <summary>
/// §4.2 fail-closed identity coverage: a <see cref="RelayIdentityPin.Pinned"/>
/// identity that disagrees with the live signing key material aborts the real
/// <see cref="RelayStartupWorkflow"/> boot before any socket binds. Runs on the
/// Sqlite harness composition (the identity gate is provider-independent); the
/// Postgres slice covers boot through the same workflow in the moderation and
/// pooled-context suites.
/// </summary>
[TestFixture]
public sealed class TestRelayServerIdentityPinTests
{
    [Test]
    public async Task StartupWorkflow_WithMismatchedIdentityPin_FailsIdentityStep_BeforeAnySocketBinds()
    {
        var unrelatedIdentity = PublicIdentityId.New();
        await using var boot = await TestRelayServer.ComposeAsync(
            initialPolicy: null,
            rateLimiterOptions: null,
            postgresOptions: null,
            identityPin: new RelayIdentityPin.Pinned(unrelatedIdentity)).ConfigureAwait(false);

        // The identity step itself is the failure point — assert its real error code.
        var identityStep = boot.Steps.OfType<ResolveRelayIdentityStep>().Single();
        var stepResult = await identityStep.ExecuteAsync(new RelayLifecycleContext()).ConfigureAwait(false);
        stepResult.IsFailure.Should().BeTrue();
        stepResult.Error.Code.Should().Be(RelayLifecycleErrorCodes.IdentityMismatch);

        // The real workflow propagates the step's failure code (no STARTUP_FAILED
        // re-coding) — and nothing ever reached the socket-binding steps.
        var context = new RelayLifecycleContext();
        var workflowResult = await new RelayStartupWorkflow(boot.Steps, NullLogger<RelayStartupWorkflow>.Instance)
            .RunAsync(context)
            .ConfigureAwait(false);
        workflowResult.IsFailure.Should().BeTrue();
        workflowResult.Error.Code.Should().Be(RelayLifecycleErrorCodes.IdentityMismatch);
        context.StartedComponents.Should().BeEmpty("the identity gate fails before STUN/transport ever start");

        boot.Transport.IsRunning.Should().BeFalse();
        boot.Transport.BoundPort.Should().BeNull("the gRPC listener must never bind on an identity-pin mismatch");
        boot.StunResponder.BoundEndpoint.Should().BeNull("the STUN responder must never bind on an identity-pin mismatch");
    }

    [Test]
    public async Task StartAsync_BootsThroughSharedWorkflow_BindsTransportAndStun()
    {
        // The Sqlite happy path runs the identical workflow with an Unpinned
        // identity — the real VerifyRelayIdentity re-derivation must pass.
        // SwarmTracker is outside RelayFeatureFlags.DefaultCore, so the policy
        // must enable it explicitly for the STUN responder to bind.
        await using var relay = await TestRelayServer.StartAsync(
                new RelayHostingPolicy(enabledFeatures: RelayFeatureFlags.All))
            .ConfigureAwait(false);

        relay.RelayIdentityId.IsValid.Should().BeTrue();
        relay.Endpoint.Should().NotBeNull();
        relay.Endpoint.Port.Should().BeGreaterThan(0);
        relay.StunEndpoint.Should().NotBeNull("SwarmTracker is enabled, so STUN must be listening");
    }
}
