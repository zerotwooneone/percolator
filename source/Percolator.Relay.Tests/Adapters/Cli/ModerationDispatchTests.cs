using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Hosting;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Relay.Adapters.Cli;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Adapters.Cli;

[TestFixture]
public sealed class ModerationDispatchTests
{
    [Test]
    public async Task DispatchAsync_ListRegistrations_CallsGetPendingAndReturnsListVerbatim()
    {
        var relayId = PublicIdentityId.New();
        var pending = new List<PendingMailboxRegistration>
        {
            new(relayId, PublicIdentityId.New(), IdentityKey.FromBytes(new byte[32]), RegistrationModerationStatus.PendingApproval, DateTimeOffset.UnixEpoch),
        };
        var service = new RecordingModerationService { PendingResult = pending };
        var dispatch = new ModerationDispatch(service);

        var result = await dispatch.DispatchAsync(new ListRegistrationsCliVerb(), relayId);

        result.Should().BeSameAs(pending);
        service.Calls.Should().Equal($"list:{relayId}");
    }

    [TestCase("Approve", "approve")]
    [TestCase("Reject", "reject")]
    [TestCase("Block", "block")]
    public async Task DispatchAsync_DecideRegistration_InvokesMatchingServiceMethod(
        string decisionName, string expectedMethod)
    {
        var relayId = PublicIdentityId.New();
        var applicant = PublicIdentityId.New();
        var service = new RecordingModerationService();
        var dispatch = new ModerationDispatch(service);

        var result = await dispatch.DispatchAsync(new DecideRegistrationCliVerb(Enum.Parse<ModerationDecision>(decisionName), applicant), relayId);

        result.IsSuccess.Should().BeTrue();
        service.Calls.Should().Equal($"{expectedMethod}:{relayId}:{applicant}");
    }

    [Test]
    public async Task DispatchAsync_DecideRegistration_ReturnsServiceFailureVerbatim()
    {
        var service = new RecordingModerationService
        {
            DecisionResult = DomainResult.Failure(new DomainError("MODERATION_FAILED", "already decided")),
        };
        var dispatch = new ModerationDispatch(service);

        var result = await dispatch.DispatchAsync(
            new DecideRegistrationCliVerb(ModerationDecision.Reject, PublicIdentityId.New()),
            PublicIdentityId.New());

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MODERATION_FAILED");
    }

    /// <summary>Records invoked method names and argument identities; returns canned results.</summary>
    private sealed class RecordingModerationService : IExchangeRegistrationModerationService
    {
        public List<string> Calls { get; } = new();
        public IReadOnlyList<PendingMailboxRegistration> PendingResult { get; set; } =
            Array.Empty<PendingMailboxRegistration>();
        public DomainResult DecisionResult { get; set; } = DomainResult.Success();

        public Task<IReadOnlyList<PendingMailboxRegistration>> GetPendingRegistrationsAsync(
            PublicIdentityId relayIdentityId,
            CancellationToken ct = default)
        {
            Calls.Add($"list:{relayIdentityId}");
            return Task.FromResult(PendingResult);
        }

        public Task<DomainResult> ApproveAsync(
            PublicIdentityId relayIdentityId,
            PublicIdentityId applicantIdentityId,
            CancellationToken ct = default) =>
            Decide("approve", relayIdentityId, applicantIdentityId);

        public Task<DomainResult> RejectAsync(
            PublicIdentityId relayIdentityId,
            PublicIdentityId applicantIdentityId,
            CancellationToken ct = default) =>
            Decide("reject", relayIdentityId, applicantIdentityId);

        public Task<DomainResult> BlockAsync(
            PublicIdentityId relayIdentityId,
            PublicIdentityId applicantIdentityId,
            CancellationToken ct = default) =>
            Decide("block", relayIdentityId, applicantIdentityId);

        private Task<DomainResult> Decide(
            string method,
            PublicIdentityId relayIdentityId,
            PublicIdentityId applicantIdentityId)
        {
            Calls.Add($"{method}:{relayIdentityId}:{applicantIdentityId}");
            return Task.FromResult(DecisionResult);
        }
    }
}
