using System;
using Percolator.Domain.Identities;
using Percolator.Relay.Adapters.Cli;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Adapters.Cli;

[TestFixture]
public sealed class CliVerbParserTests
{
    [Test]
    public void Parse_WithNoArgs_ReturnsServe()
    {
        var result = CliVerbParser.Parse([]);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<ServeCliVerb>();
    }

    [Test]
    public void Parse_WithServe_ReturnsServe()
    {
        var result = CliVerbParser.Parse(["serve"]);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<ServeCliVerb>();
    }

    [Test]
    public void Parse_WithAdminRegistrationsList_ReturnsListRegistrations()
    {
        var result = CliVerbParser.Parse(["admin", "registrations", "list"]);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<ListRegistrationsCliVerb>();
    }

    [TestCase("approve", "Approve")]
    [TestCase("reject", "Reject")]
    [TestCase("block", "Block")]
    public void Parse_WithDecisionVerbAndValidApplicant_ReturnsDecideRegistration(
        string decisionArg, string expectedName)
    {
        var applicant = PublicIdentityId.New();

        var result = CliVerbParser.Parse(["admin", "registrations", decisionArg, applicant.ToString()]);

        result.IsSuccess.Should().BeTrue();
        var decide = result.Value.Should().BeOfType<DecideRegistrationCliVerb>().Which;
        decide.Decision.Should().Be(Enum.Parse<ModerationDecision>(expectedName));
        decide.Applicant.Should().Be(applicant);
    }

    [Test]
    public void Parse_WithInitOut_ReturnsInitWithDirectory()
    {
        var result = CliVerbParser.Parse(["init", "--out", "/srv/relay-secrets"]);

        result.IsSuccess.Should().BeTrue();
        var init = result.Value.Should().BeOfType<InitCliVerb>().Which;
        init.OutputDirectory.Path.Should().Be("/srv/relay-secrets");
    }

    [Test]
    public void Parse_WithInitRelativeDir_ReturnsFailure()
    {
        // WritableDirectoryPath requires a rooted path — relative dirs fail at
        // the VO boundary, not as a usage error.
        var result = CliVerbParser.Parse(["init", "--out", "secrets"]);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
    }

    [Test]
    public void Parse_WithIdentity_ReturnsIdentity()
    {
        var result = CliVerbParser.Parse(["identity"]);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<IdentityCliVerb>();
    }

    [Test]
    public void Parse_WithMigrate_ReturnsMigrate()
    {
        var result = CliVerbParser.Parse(["migrate"]);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<MigrateCliVerb>();
    }

    [Test]
    public void Parse_WithHealthcheck_ReturnsHealthcheck()
    {
        var result = CliVerbParser.Parse(["healthcheck"]);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<HealthcheckCliVerb>();
    }

    [TestCase("admin")]
    [TestCase("admin", "registrations")]
    [TestCase("admin", "registrations", "approve")]
    [TestCase("admin", "registrations", "approve", "extra-arg", "trailing")]
    [TestCase("admin", "registrations", "list", "trailing")]
    [TestCase("admin", "registrations", "frob", "00000000-0000-0000-0000-000000000001")]
    [TestCase("admin", "registrations", "approve", "not-a-guid")]
    [TestCase("admin", "registrations", "approve", "00000000-0000-0000-0000-000000000000")]
    [TestCase("admin", "users", "list")]
    [TestCase("frob")]
    [TestCase("serve", "extra")]
    [TestCase("init")]
    [TestCase("init", "--out")]
    [TestCase("init", "out", "/srv/x")]
    [TestCase("init", "--out", "/srv/x", "trailing")]
    [TestCase("identity", "extra")]
    [TestCase("migrate", "extra")]
    [TestCase("healthcheck", "extra")]
    public void Parse_WithMalformedArgv_ReturnsUsageError(params string[] argv)
    {
        var result = CliVerbParser.Parse(argv);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.UsageError);
    }
}
