using System.Net;
using System.Net.Sockets;
using Percolator.Relay.Adapters.Cli;
using Percolator.Relay.Adapters.Environment;
using Percolator.Relay.Tests.Adapters.Environment;

namespace Percolator.Relay.Tests;

/// <summary>
/// CLI smoke tests over <see cref="Program.RunAsync"/> (§4.3): a dictionary-
/// backed env + invalid argv never reaches DI (→ 2); a valid argv with an
/// unbound env stops at the Phase-1 binder (→ 3), still without any DB or
/// socket activity.
/// </summary>
[TestFixture]
public sealed class ProgramSmokeTests
{
    private static readonly IEnvVarSource EmptyEnv = new DictionaryEnvVarSource();

    [Test]
    public async Task RunAsync_UnknownVerb_ReturnsUsageError()
    {
        var code = await Program.RunAsync(["bogus"], EmptyEnv);

        code.Should().Be((int)HostExitCode.UsageError);
    }

    [Test]
    public async Task RunAsync_PartialAdminVerb_ReturnsUsageError()
    {
        var code = await Program.RunAsync(["admin"], EmptyEnv);

        code.Should().Be((int)HostExitCode.UsageError);
    }

    [Test]
    public async Task RunAsync_AdminRegistrationsWithoutDecision_ReturnsUsageError()
    {
        var code = await Program.RunAsync(["admin", "registrations"], EmptyEnv);

        code.Should().Be((int)HostExitCode.UsageError);
    }

    [Test]
    public async Task RunAsync_UnknownAdminDecision_ReturnsUsageError()
    {
        var code = await Program.RunAsync(
            ["admin", "registrations", "frob", "00000000-0000-0000-0000-000000000001"], EmptyEnv);

        code.Should().Be((int)HostExitCode.UsageError);
    }

    [Test]
    public async Task RunAsync_DecisionWithoutIdentity_ReturnsUsageError()
    {
        var code = await Program.RunAsync(["admin", "registrations", "approve"], EmptyEnv);

        code.Should().Be((int)HostExitCode.UsageError);
    }

    [Test]
    public async Task RunAsync_DecisionWithNonIdentityArg_ReturnsUsageError()
    {
        var code = await Program.RunAsync(
            ["admin", "registrations", "approve", "not-an-identity"], EmptyEnv);

        code.Should().Be((int)HostExitCode.UsageError);
    }

    [Test]
    public async Task RunAsync_ListWithExtraArg_ReturnsUsageError()
    {
        var code = await Program.RunAsync(["admin", "registrations", "list", "extra"], EmptyEnv);

        code.Should().Be((int)HostExitCode.UsageError);
    }

    [Test]
    public async Task RunAsync_ServeWithEmptyEnv_StopsAtBinderWithConfigurationError()
    {
        var code = await Program.RunAsync(["serve"], EmptyEnv);

        code.Should().Be((int)HostExitCode.ConfigurationError);
    }

    [Test]
    public async Task RunAsync_DefaultServeWithEmptyEnv_StopsAtBinderWithConfigurationError()
    {
        var code = await Program.RunAsync([], EmptyEnv);

        code.Should().Be((int)HostExitCode.ConfigurationError);
    }

    [Test]
    public async Task RunAsync_AdminListWithEmptyEnv_StopsAtBinderWithConfigurationError()
    {
        var code = await Program.RunAsync(["admin", "registrations", "list"], EmptyEnv);

        code.Should().Be((int)HostExitCode.ConfigurationError);
    }

    [Test]
    public async Task RunAsync_AdminDecisionWithEmptyEnv_StopsAtBinderWithConfigurationError()
    {
        var code = await Program.RunAsync(
            ["admin", "registrations", "approve", "00000000-0000-0000-0000-000000000001"], EmptyEnv);

        code.Should().Be((int)HostExitCode.ConfigurationError);
    }

    [Test]
    public async Task RunAsync_MigrateWithEmptyEnv_StopsAtBinderWithConfigurationError()
    {
        var code = await Program.RunAsync(["migrate"], EmptyEnv);

        code.Should().Be((int)HostExitCode.ConfigurationError);
    }

    [Test]
    public async Task RunAsync_IdentityWithoutPublicKeyFile_ReturnsConfigurationError()
    {
        var code = await Program.RunAsync(["identity"], EmptyEnv);

        code.Should().Be((int)HostExitCode.ConfigurationError);
    }

    [Test]
    public async Task RunAsync_HealthcheckToClosedPort_ReturnsUnhealthy()
    {
        // Point the probe at a port nothing listens on — a real TCP connect
        // attempt, no mocking of the socket layer. Bound from a port-0 listener
        // then released: the probe-release race is benign here because no relay
        // test may ever legitimately hold a non-canonical port.
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var freePort = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var env = new DictionaryEnvVarSource(new Dictionary<string, string>
        {
            ["PERCOLATOR_RELAY__TRANSPORT__PORT"] = freePort.ToString(),
        });

        var code = await Program.RunAsync(["healthcheck"], env);

        code.Should().Be((int)HostExitCode.Unhealthy);
    }

    [Test]
    public async Task RunAsync_InitWritesSecretsAndReturnsSuccess()
    {
        var dir = Path.Combine(
            TestContext.CurrentContext.WorkDirectory, $"init-smoke-{Guid.NewGuid():N}");
        try
        {
            var code = await Program.RunAsync(["init", "--out", dir], EmptyEnv);

            code.Should().Be((int)HostExitCode.Success);
            File.Exists(Path.Combine(dir, "relay_signing_private_key")).Should().BeTrue();
            File.Exists(Path.Combine(dir, "relay_signing_public_key")).Should().BeTrue();
            File.Exists(Path.Combine(dir, "relay_server_secret_params")).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
