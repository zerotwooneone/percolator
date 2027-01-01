using System;
using System.IO;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Relay.Adapters.Cli;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Adapters.Cli;

[TestFixture]
public sealed class ConsoleModerationRendererTests
{
    private static readonly IdentityKey TestKey =
        IdentityKey.FromBytes(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

    [Test]
    public void RenderPendingRegistrations_WritesPublicFieldsToStdout_AndNothingToStderr()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var relayId = PublicIdentityId.New();
        var applicant = PublicIdentityId.New();
        var registration = new PendingMailboxRegistration(
            relayId,
            applicant,
            TestKey, RegistrationModerationStatus.PendingApproval,
            new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
        var renderer = new ConsoleModerationRenderer(stdout, stderr);

        renderer.RenderPendingRegistrations(new[] { registration });

        stdout.ToString()
            .Should().Contain(applicant.ToString())
            .And.Contain(nameof(RegistrationModerationStatus.PendingApproval))
            .And.Contain(relayId.ToString());
        stderr.ToString().Should().BeEmpty();
    }

    [Test]
    public void RenderError_WritesCodeAndDescriptionToStderr_AndNothingToStdout()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var renderer = new ConsoleModerationRenderer(stdout, stderr);

        renderer.RenderError(new DomainError(RelayHostErrorCodes.DbUnreachable, "postgres refused"));

        stderr.ToString()
            .Should().Contain(RelayHostErrorCodes.DbUnreachable)
            .And.Contain("postgres refused");
        stdout.ToString().Should().BeEmpty();
    }
}
