using Percolator.Domain.Identities;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Domain;

[TestFixture]
public class CliVerbTests
{
    [Test]
    public void DecideRegistrationCliVerb_CarriesDecisionAndApplicant()
    {
        var applicant = PublicIdentityId.New();

        CliVerb verb = new DecideRegistrationCliVerb(ModerationDecision.Block, applicant);

        var decide = verb.Should().BeOfType<DecideRegistrationCliVerb>().Which;
        decide.Decision.Should().Be(ModerationDecision.Block);
        decide.Applicant.Should().Be(applicant);
    }

    [Test]
    public void ListRegistrationsCliVerb_IsItsOwnVariant_CarryingNoDecisionOrApplicant()
    {
        CliVerb verb = new ListRegistrationsCliVerb();

        verb.Should().BeOfType<ListRegistrationsCliVerb>();
    }

    [Test]
    public void ServeCliVerb_IsItsOwnVariant()
    {
        CliVerb verb = new ServeCliVerb();

        verb.Should().BeOfType<ServeCliVerb>();
    }

    [Test]
    public void ModerationDecision_ContainsOnlyDecisions_ListPendingIsUnrepresentable()
    {
        Enum.GetValues<ModerationDecision>().Should().BeEquivalentTo(
            new[] { ModerationDecision.Approve, ModerationDecision.Reject, ModerationDecision.Block });
    }
}
