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
    public void Parse_WithMalformedArgv_ReturnsUsageError(params string[] argv)
    {
        var result = CliVerbParser.Parse(argv);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(RelayHostErrorCodes.UsageError);
    }
}
