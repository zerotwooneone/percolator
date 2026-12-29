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
}
