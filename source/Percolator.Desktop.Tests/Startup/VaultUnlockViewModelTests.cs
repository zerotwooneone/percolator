// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Startup.ViewModels;
using Percolator.Domain.Identities;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Desktop.Tests.Startup;

[TestFixture]
public sealed class VaultUnlockViewModelTests
{
    private Mock<IDatabaseUnlockCoordinator> _unlockCoordinator = null!;
    private Mock<IWindowHandoffCoordinator> _handoff = null!;
    private Mock<IPersonaDirectory> _personas = null!;
    private Mock<IDesktopSettingsRepository> _settings = null!;
    private Mock<IExchangeDirectory> _exchanges = null!;
    private Mock<IPortReservationService> _ports = null!;
    private VaultUnlockViewModel _vm = null!;

    [SetUp]
    public void SetUp()
    {
        _unlockCoordinator = new Mock<IDatabaseUnlockCoordinator>(MockBehavior.Strict);
        _handoff = new Mock<IWindowHandoffCoordinator>(MockBehavior.Strict);
        _personas = new Mock<IPersonaDirectory>(MockBehavior.Strict);
        _settings = new Mock<IDesktopSettingsRepository>(MockBehavior.Strict);
        _exchanges = new Mock<IExchangeDirectory>(MockBehavior.Strict);
        _ports = new Mock<IPortReservationService>(MockBehavior.Strict);
        _settings
            .Setup(s => s.GetAppSettingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        _vm = new VaultUnlockViewModel(
            _unlockCoordinator.Object, _handoff.Object, NullLogger<VaultUnlockViewModel>.Instance);
    }

    /// <summary>
    /// A session whose <see cref="IAuthenticatedSession.Services"/> resolves the persona
    /// directory — the VM reaches it at the post-unlock seam, not via its constructor.
    /// </summary>
    private Mock<IAuthenticatedSession> CreateSession()
    {
        var services = new Mock<IServiceProvider>();
        services
            .Setup(p => p.GetService(typeof(IPersonaDirectory)))
            .Returns(_personas.Object);
        services
            .Setup(p => p.GetService(typeof(IDesktopSettingsRepository)))
            .Returns(_settings.Object);
        services
            .Setup(p => p.GetService(typeof(IExchangeDirectory)))
            .Returns(_exchanges.Object);
        services
            .Setup(p => p.GetService(typeof(IPortReservationService)))
            .Returns(_ports.Object);
        var session = new Mock<IAuthenticatedSession>();
        session.SetupGet(s => s.Services).Returns(services.Object);
        return session;
    }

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
        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry>
            {
                new(PublicIdentityId.New(), "Alice", false, 0)
            });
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
        var persona = new PersonaDirectoryEntry(PublicIdentityId.New(), "Alice", true, 0);

        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.Success(session.Object));
        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry> { persona });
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
            "a sole auto-start persona must skip the gate and launch straight into the shell");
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
        _personas.Verify(
            d => d.ListAsync(It.IsAny<CancellationToken>()),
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
        var decoySession = new Mock<IAuthenticatedSession>();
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
        var persona = new PersonaDirectoryEntry(PublicIdentityId.New(), "Alice", true, 0);

        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.Success(session.Object));
        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry> { persona });
        _handoff
            .Setup(h => h.TransitionToMainShellAsync(
                session.Object,
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated handoff failure"));

        _vm.Password = "correct";

        Assert.ThrowsAsync<InvalidOperationException>(
            () => _vm.UnlockCommand.ExecuteAsync(null));
    }

    [Test]
    public async Task Unlock_TwoAutoStartPersonas_FallsBackToGate()
    {
        var session = CreateSession();
        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.Success(session.Object));
        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry>
            {
                new(PublicIdentityId.New(), "Alice", true, 0),
                new(PublicIdentityId.New(), "Bob", true, 1)
            });
        _handoff
            .Setup(h => h.TransitionToGateAsync(session.Object, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _vm.Password = "correct";
        await _vm.UnlockCommand.ExecuteAsync(null);

        _handoff.Verify(
            h => h.TransitionToGateAsync(session.Object, It.IsAny<CancellationToken>()),
            Times.Once,
            "auto-start requires exactly one flagged persona — two must surface the gate");
    }

    [Test]
    public async Task Unlock_AutoStart_WithPersistedExchange_YieldsExchangeDescriptors()
    {
        var session = CreateSession();
        var persona = new PersonaDirectoryEntry(PublicIdentityId.New(), "Alice", true, 0);
        var relayId = Guid.NewGuid();
        var exchangeEntry = new ExchangeDirectoryEntry(
            relayId, "Local Relay", "percolator://127.0.0.1:5102", 5102, IsSelfHosted: true, Array.Empty<Guid>());

        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.Success(session.Object));
        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry> { persona });
        _settings
            .Setup(s => s.GetAppSettingAsync(VaultSettingKeys.SelectedExchangeIds, It.IsAny<CancellationToken>()))
            .ReturnsAsync($"[\"{relayId}\"]");
        _settings
            .Setup(s => s.GetAsync(relayId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentityLaunchSettings?)null);
        _settings
            .Setup(s => s.SaveAsync(
                It.IsAny<Guid>(), It.IsAny<IdentityLaunchSettings>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { exchangeEntry });
        _exchanges
            .Setup(e => e.StartSelfHostedEndpointAsync(
                It.IsAny<ExchangeLaunchDescriptor>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int?)5102);
        var lease = new Mock<IPortLease>();
        lease.SetupGet(l => l.Port).Returns(5102);
        _ports
            .Setup(p => p.AcquireAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lease.Object);
        _handoff
            .Setup(h => h.TransitionToMainShellAsync(
                session.Object,
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _vm.Password = "correct";
        await _vm.UnlockCommand.ExecuteAsync(null);

        _handoff.Verify(
            h => h.TransitionToMainShellAsync(
                session.Object,
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.Is<IReadOnlyList<ExchangeLaunchDescriptor>>(l =>
                    l.Count == 1 && l[0].RelayIdentityId == relayId && l[0].RequestedPort == 5102),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "the persisted exchange selection must auto-launch alongside the persona");
        _handoff.Verify(
            h => h.TransitionToGateAsync(It.IsAny<IAuthenticatedSession>(), It.IsAny<CancellationToken>()),
            Times.Never);
        lease.Verify(l => l.Dispose(), Times.Never,
            "a successfully handed-off lease is owned by the handoff, not the VM");
    }

    [Test]
    public async Task Unlock_AutoStart_WhenExchangePortUnavailable_FallsBackToGate()
    {
        var session = CreateSession();
        var persona = new PersonaDirectoryEntry(PublicIdentityId.New(), "Alice", true, 0);
        var relayId = Guid.NewGuid();
        var exchangeEntry = new ExchangeDirectoryEntry(
            relayId, "Local Relay", "percolator://127.0.0.1:5102", 5102, IsSelfHosted: true, Array.Empty<Guid>());

        _unlockCoordinator
            .Setup(c => c.UnlockAsync(It.IsAny<VaultPassphrase>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UnlockResult.Success(session.Object));
        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry> { persona });
        _settings
            .Setup(s => s.GetAppSettingAsync(VaultSettingKeys.SelectedExchangeIds, It.IsAny<CancellationToken>()))
            .ReturnsAsync($"[\"{relayId}\"]");
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { exchangeEntry });
        _ports
            .Setup(p => p.AcquireAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IPortLease?)null);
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
