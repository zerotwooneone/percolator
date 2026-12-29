// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Moq;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Startup.Services;
using Percolator.Desktop.Features.Startup.ViewModels;
using Percolator.Domain.Identities;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Desktop.Tests.Startup;

[TestFixture]
public sealed class VaultUnlockViewModelTests
{
    private Mock<IDatabaseUnlockCoordinator> _unlockCoordinator = null!;
    private Mock<IWindowHandoffCoordinator> _handoff = null!;
    private VaultUnlockViewModel _vm = null!;

    [SetUp]
    public void SetUp()
    {
        _unlockCoordinator = new Mock<IDatabaseUnlockCoordinator>(MockBehavior.Strict);
        _handoff = new Mock<IWindowHandoffCoordinator>(MockBehavior.Strict);
        _vm = new VaultUnlockViewModel(
            _unlockCoordinator.Object, _handoff.Object);
    }

    /// <summary>
    /// The VM never resolves session collaborators itself — the auto-start plan comes from
    /// the handoff coordinator's composition seam, so a bare session suffices.
    /// </summary>
    private static Mock<IAuthenticatedSession> CreateSession() => new();

    [TearDown]
    public void TearDown()
    {
        _vm.Dispose();
    }

    [Test]
    public async Task Unlock_MasterSuccess_WithoutAutoStart_TransitionsToGateWithSession()
    {
        var session = CreateSession();
        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.Success(session.Object));
        _handoff
            .Setup(h => h.ResolveAutoStartLaunchAsync(session.Object, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AutoStartLaunchPlan?)null);
        _handoff
            .Setup(h => h.TransitionToGateAsync(session.Object, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _vm.Password = "correct";
        await _vm.UnlockCommand.ExecuteAsync(null);

        _handoff.Verify(
            h => h.TransitionToGateAsync(session.Object, It.IsAny<CancellationToken>()),
            Times.Once);
        _vm.ErrorMessage.Should().BeNull();
        _vm.IsBusy.Should().BeFalse();
    }

    [Test]
    public async Task Unlock_InvalidCredentials_SetsInlineError_AndIncrementsShakeNonce()
    {
        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.InvalidCredentials());

        var previousNonce = _vm.FailedAttemptNonce;
        _vm.Password = "wrong";
        await _vm.UnlockCommand.ExecuteAsync(null);

        _vm.ErrorMessage.Should().Be("Incorrect password. Please try again.");
        _vm.FailedAttemptNonce.Should().Be(previousNonce + 1,
            "the view's shake animation triggers off the nonce increment");
        _handoff.Verify(
            h => h.TransitionToGateAsync(It.IsAny<IAuthenticatedSession>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _handoff.Verify(
            h => h.TransitionToMainShellAsync(
                It.IsAny<IAuthenticatedSession>(),
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task Unlock_MasterSuccess_WithAutoStart_LaunchesShell()
    {
        var session = CreateSession();
        var persona = new PersonaLaunchDescriptor(PublicIdentityId.New(), "Alice");

        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.Success(session.Object));
        _handoff
            .Setup(h => h.ResolveAutoStartLaunchAsync(session.Object, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AutoStartLaunchPlan(persona, Array.Empty<ExchangeLaunchDescriptor>()));
        _handoff
            .Setup(h => h.TransitionToMainShellAsync(
                session.Object,
                It.Is<IReadOnlyList<PersonaLaunchDescriptor>>(l =>
                    l.Count == 1 && l[0].IdentityId == persona.IdentityId && l[0].DisplayName == "Alice"),
                It.Is<IReadOnlyList<ExchangeLaunchDescriptor>>(l => l.Count == 0),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _vm.Password = "correct";
        await _vm.UnlockCommand.ExecuteAsync(null);

        _handoff.Verify(
            h => h.TransitionToMainShellAsync(
                session.Object,
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "a resolved auto-start plan must skip the gate and launch straight into the shell");
        _handoff.Verify(
            h => h.TransitionToGateAsync(It.IsAny<IAuthenticatedSession>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task ForceGateUnlock_WithAutoStart_SkipsAutoStart_AndTransitionsToGate()
    {
        var session = CreateSession();
        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.Success(session.Object));
        _handoff
            .Setup(h => h.TransitionToGateAsync(session.Object, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _vm.Password = "correct";
        await _vm.ForceGateUnlockCommand.ExecuteAsync(null);

        _handoff.Verify(
            h => h.TransitionToGateAsync(session.Object, It.IsAny<CancellationToken>()),
            Times.Once,
            "the Shift-override path must always land on the Identity Gate");
        _handoff.Verify(
            h => h.ResolveAutoStartLaunchAsync(It.IsAny<IAuthenticatedSession>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "the Shift-override path must not evaluate auto-start preferences");
    }

    [Test]
    public async Task Unlock_WhileBusy_DoesNothing()
    {
        _vm.Password = "anything";
        _vm.IsBusy = true;

        await _vm.UnlockCommand.ExecuteAsync(null);

        _unlockCoordinator.Verify(
            c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "a second unlock must not start while key derivation is in flight");
        _vm.FailedAttemptNonce.Should().Be(0);
    }

    [Test]
    public async Task Unlock_DuressActivated_TransitionsToGateWithDecoySession_NoError()
    {
        var decoySession = CreateSession();
        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.DuressActivated(decoySession.Object));
        _handoff
            .Setup(h => h.TransitionToGateAsync(decoySession.Object, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _vm.Password = "duress-phrase";
        await _vm.UnlockCommand.ExecuteAsync(null);

        _handoff.Verify(
            h => h.TransitionToGateAsync(decoySession.Object, It.IsAny<CancellationToken>()),
            Times.Once,
            "duress must transition to the gate with the decoy-vault session so personas persist");
        _vm.ErrorMessage.Should().BeNull("duress activation must never surface error UI");
        _vm.FailedAttemptNonce.Should().Be(0, "duress must not trigger the failed-attempt shake");
        _vm.IsBusy.Should().BeFalse();
    }

    [Test]
    public async Task Unlock_CoordinatorThrows_SurfacesGenericUnlockFailure()
    {
        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Decoy vault initialization failed."));

        _vm.Password = "duress-phrase";
        await _vm.UnlockCommand.ExecuteAsync(null);

        _vm.ErrorMessage.Should().Be("The vault could not be unlocked. Please try again.",
            "a decoy-init failure must surface as a generic unlock failure");
        _vm.FailedAttemptNonce.Should().Be(0,
            "a generic failure must not increment the failed-attempt shake nonce — " +
            "it is indistinguishable from a credential rejection to observers");
        _vm.IsBusy.Should().BeFalse();
        _handoff.Verify(
            h => h.TransitionToGateAsync(It.IsAny<IAuthenticatedSession>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task Unlock_AutoStartHandoffThrows_Propagates()
    {
        var session = CreateSession();
        var persona = new PersonaLaunchDescriptor(PublicIdentityId.New(), "Alice");

        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.Success(session.Object));
        _handoff
            .Setup(h => h.ResolveAutoStartLaunchAsync(session.Object, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AutoStartLaunchPlan(persona, Array.Empty<ExchangeLaunchDescriptor>()));
        _handoff
            .Setup(h => h.TransitionToMainShellAsync(
                session.Object,
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated handoff failure"));

        _vm.Password = "correct";

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _vm.UnlockCommand.ExecuteAsync(null));
    }

    [Test]
    public async Task Unlock_AutoStart_WhenExchangePortUnavailable_FallsBackToGate()
    {
        var session = CreateSession();
        var persona = new PersonaLaunchDescriptor(PublicIdentityId.New(), "Alice");

        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.Success(session.Object));
        _handoff
            .Setup(h => h.ResolveAutoStartLaunchAsync(session.Object, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AutoStartLaunchPlan(persona, null));
        _handoff
            .Setup(h => h.TransitionToGateAsync(session.Object, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _vm.Password = "correct";
        await _vm.UnlockCommand.ExecuteAsync(null);

        _handoff.Verify(
            h => h.TransitionToGateAsync(session.Object, It.IsAny<CancellationToken>()),
            Times.Once,
            "an exchange that cannot bind any port surfaces on the gate, not a silent drop");
        _handoff.Verify(
            h => h.TransitionToMainShellAsync(
                It.IsAny<IAuthenticatedSession>(),
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
