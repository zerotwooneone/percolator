using FluentAssertions;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security;

namespace Percolator.Domain.Tests.Security;

[TestFixture]
public sealed class SafetyNumberGeneratorTests
{
    private static PublicIdentityId Id(byte seed) => new(new Guid(
        Enumerable.Range(0, 16).Select(i => (byte)(seed + i)).ToArray()));

    private static IdentityKey Key(byte seed) =>
        IdentityKey.FromSpan(Enumerable.Range(0, 32).Select(i => (byte)(seed + i)).ToArray());

    [Test]
    public void Fingerprint_IsDeterministic_AndSixtyDigits()
    {
        var a = Compute60DigitFingerprint(Id(1), Key(10), Id(2), Key(20));
        var b = Compute60DigitFingerprint(Id(1), Key(10), Id(2), Key(20));

        a.Should().Be(b);
        a.Should().HaveLength(60);
        a.Should().MatchRegex("^[0-9]{60}$");
    }

    [Test]
    public void Fingerprint_IsPartyOrderIndependent()
    {
        var local = Id(3);
        var remote = Id(4);
        var localKey = Key(30);
        var remoteKey = Key(40);

        Compute60DigitFingerprint(local, localKey, remote, remoteKey)
            .Should().Be(Compute60DigitFingerprint(remote, remoteKey, local, localKey),
                "both parties must compute the same number to compare out-of-band");
    }

    [Test]
    public void Fingerprint_Changes_WhenEitherKeyRotates()
    {
        var baseline = Compute60DigitFingerprint(Id(5), Key(50), Id(6), Key(60));

        Compute60DigitFingerprint(Id(5), Key(51), Id(6), Key(60)).Should().NotBe(baseline);
        Compute60DigitFingerprint(Id(5), Key(50), Id(6), Key(61)).Should().NotBe(baseline);
        Compute60DigitFingerprint(Id(7), Key(50), Id(6), Key(60)).Should().NotBe(baseline,
            "the identity id is bound into the fingerprint");
    }

    [Test]
    public void FormatSafetyNumberBlocks_ProducesThreeLinesOfFourGroups()
    {
        var raw60 = new string('9', 60);

        var formatted = SafetyNumberGenerator.FormatSafetyNumberBlocks(raw60);

        var lines = formatted.Split('\n');
        lines.Should().HaveCount(3);
        foreach (var line in lines)
        {
            line.Split(' ').Should().HaveCount(4);
            line.Should().HaveLength(4 * 5 + 3);
        }

        formatted.Where(char.IsDigit).Should().HaveCount(60);
    }

    [Test]
    public void FormatSafetyNumberBlocks_RejectsWrongLength()
    {
        var act = () => SafetyNumberGenerator.FormatSafetyNumberBlocks("12345");

        act.Should().Throw<ArgumentException>();
    }

    private static string Compute60DigitFingerprint(
        PublicIdentityId localId, IdentityKey localKey,
        PublicIdentityId remoteId, IdentityKey remoteKey) =>
        SafetyNumberGenerator.Compute60DigitFingerprint(localId, localKey, remoteId, remoteKey);
}
