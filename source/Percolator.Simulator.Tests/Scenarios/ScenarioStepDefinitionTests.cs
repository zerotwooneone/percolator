using System.Text.Json;
using NUnit.Framework;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Scenarios.Model;

namespace Percolator.Simulator.Tests.Scenarios;

[TestFixture]
public sealed class ScenarioStepDefinitionTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [Test]
    public void IntroducePeerStep_DeserializesFromDiscriminator()
    {
        const string json = """
            {
              "$type": "IntroducePeer",
              "initiatorAlias": "Alice",
              "channelPeerAlias": "Bob",
              "candidateAlias": "Carol",
              "note": "a note"
            }
            """;

        var step = JsonSerializer.Deserialize<ScenarioStepDefinition>(json, JsonOptions);

        var introduce = step.Should().BeOfType<IntroducePeerStep>().Subject;
        introduce.InitiatorAlias.Should().Be("Alice");
        introduce.ChannelPeerAlias.Should().Be("Bob");
        introduce.CandidateAlias.Should().Be("Carol");
        introduce.Note.Should().Be("a note");
    }

    [Test]
    public void RespondToIntroductionStep_DeserializesEnumDecision()
    {
        const string json = """
            {
              "$type": "RespondToIntroduction",
              "responderAlias": "Bob",
              "decision": "Decline"
            }
            """;

        var step = JsonSerializer.Deserialize<ScenarioStepDefinition>(json, JsonOptions);

        var respond = step.Should().BeOfType<RespondToIntroductionStep>().Subject;
        respond.ResponderAlias.Should().Be("Bob");
        respond.Decision.Should().Be(IntroductionConsentDecision.Decline);
    }

    [Test]
    public void IntroducePeerStep_OmitsNote_WhenNull()
    {
        const string json = """
            {
              "$type": "IntroducePeer",
              "initiatorAlias": "Alice",
              "channelPeerAlias": "Bob",
              "candidateAlias": "Carol"
            }
            """;

        var step = JsonSerializer.Deserialize<ScenarioStepDefinition>(json, JsonOptions);

        step.Should().BeOfType<IntroducePeerStep>().Which.Note.Should().BeNull();
    }
}
