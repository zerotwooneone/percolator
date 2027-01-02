namespace Percolator.Simulator.Tests.PersonaInspector;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.PersonaInspector;
using R3;

[TestFixture]
public sealed class PersonaInboundRequestsTabViewModelTests
{
    private Mock<IPersonaNodeFacade> _facade = null!;
    private List<IntroductionConsentReadModel> _introductions = null!;
    private PublicIdentityId _remotePeerId;
    private PublicIdentityId _candidatePeerId;
    private SynchronizationContext? _previousContext;

    [SetUp]
    public void SetUp()
    {
        _previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());

        _remotePeerId = PublicIdentityId.New();
        _candidatePeerId = PublicIdentityId.New();
        _introductions = new List<IntroductionConsentReadModel>();

        _facade = new Mock<IPersonaNodeFacade>();
        _facade.SetupGet(f => f.Events).Returns(new Subject<PersonaDomainEvent>());
        _facade.Setup(f => f.GetPendingInboundRequestsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<PendingInboundRequestReadModel>());
        _facade.Setup(f => f.GetPendingGroupInvitesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<PendingGroupInviteReadModel>());
        _facade.Setup(f => f.GetPendingIntroductionConsentsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _introductions.ToList());
        _facade.Setup(f => f.RespondToIntroductionConsentAsync(
                It.IsAny<IntroductionConsentId>(), It.IsAny<IntroductionConsentDecision>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());
    }

    [TearDown]
    public void TearDown() => SynchronizationContext.SetSynchronizationContext(_previousContext);

    private PersonaInboundRequestsTabViewModel CreateVm() => new(_facade.Object);

    private IntroductionConsentReadModel Consent(IntroductionConsentId? id = null) =>
        new(id ?? IntroductionConsentId.New(),
            Percolator.Domain.Channels.ValueObjects.ChannelId.New(),
            _remotePeerId,
            _candidatePeerId,
            "Carol",
            "meet my friend",
            DateTimeOffset.UtcNow);

    private IntroductionConsentDecision? CapturedDecision() => _facade.Invocations
        .Where(i => i.Method.Name == nameof(IPersonaNodeFacade.RespondToIntroductionConsentAsync))
        .Select(i => (IntroductionConsentDecision)i.Arguments[1]!)
        .SingleOrDefault();

    private static async Task WaitForAsync(Func<bool> condition, string because)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(20);
        }

        condition().Should().BeTrue(because);
    }

    [Test]
    public async Task RefreshRequestsAsync_PopulatesIntroductions()
    {
        _introductions.Add(Consent());
        using var vm = CreateVm();

        await WaitForAsync(() => vm.Introductions.Count == 1, "ctor eager load should populate introductions");

        var intro = vm.Introductions[0];
        intro.CandidateDisplayName.Should().Be("Carol");
        intro.Note.Should().Be("meet my friend");
        vm.HasAnyPendingRequests.Should().BeTrue();
    }

    [Test]
    public async Task AllowIntroduction_PassesAllowDecisionToFacade()
    {
        var consent = Consent();
        _introductions.Add(consent);
        using var vm = CreateVm();
        await WaitForAsync(() => vm.Introductions.Count == 1, "eager load");

        await vm.AllowIntroductionAsync(vm.Introductions[0], CancellationToken.None);

        CapturedDecision().Should().Be(IntroductionConsentDecision.Allow);
        var call = _facade.Invocations.Single(i => i.Method.Name == nameof(IPersonaNodeFacade.RespondToIntroductionConsentAsync));
        call.Arguments[0].Should().Be(consent.RequestId);
        vm.ErrorMessage.Should().BeNull();
    }

    [Test]
    public async Task DeclineIntroduction_PassesDeclineDecisionToFacade()
    {
        _introductions.Add(Consent());
        using var vm = CreateVm();
        await WaitForAsync(() => vm.Introductions.Count == 1, "eager load");

        await vm.DeclineIntroductionAsync(vm.Introductions[0], CancellationToken.None);

        CapturedDecision().Should().Be(IntroductionConsentDecision.Decline);
        vm.ErrorMessage.Should().BeNull();
    }

    [Test]
    public async Task AllowIntroduction_Failure_SetsErrorMessage()
    {
        _introductions.Add(Consent());
        _facade.Setup(f => f.RespondToIntroductionConsentAsync(
                It.IsAny<IntroductionConsentId>(), It.IsAny<IntroductionConsentDecision>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Failure(new DomainError("CONSENT", "consent expired")));

        using var vm = CreateVm();
        await WaitForAsync(() => vm.Introductions.Count == 1, "eager load");

        await vm.AllowIntroductionAsync(vm.Introductions[0], CancellationToken.None);

        vm.ErrorMessage.Should().Contain("Allow introduction failed");
    }

    [Test]
    public async Task RefreshRequestsAsync_EmptyIntroductions_HasNoPendingFlag()
    {
        using var vm = CreateVm();

        await vm.RefreshRequestsAsync();

        vm.Introductions.Should().BeEmpty();
        vm.HasAnyPendingRequests.Should().BeFalse();
    }
}
