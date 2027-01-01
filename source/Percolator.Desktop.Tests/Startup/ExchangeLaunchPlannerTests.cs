// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Startup.Services;
using Percolator.Domain.Identities;

namespace Percolator.Desktop.Tests.Startup;

[TestFixture]
public sealed class ExchangeLaunchPlannerTests
{
    private Mock<IPersonaDirectory> _personas = null!;
    private Mock<IExchangeDirectory> _exchanges = null!;
    private Mock<IPortReservationService> _ports = null!;
    private Mock<IDesktopSettingsRepository> _settings = null!;
    private Mock<IExchangeLaunchSelectionStore> _selectionStore = null!;
    private ExchangeLaunchPlanner _planner = null!;

    [SetUp]
    public void SetUp()
    {
        _personas = new Mock<IPersonaDirectory>(MockBehavior.Strict);
        _exchanges = new Mock<IExchangeDirectory>(MockBehavior.Strict);
        _ports = new Mock<IPortReservationService>(MockBehavior.Strict);
        _settings = new Mock<IDesktopSettingsRepository>(MockBehavior.Strict);
        _selectionStore = new Mock<IExchangeLaunchSelectionStore>(MockBehavior.Strict);
        _planner = new ExchangeLaunchPlanner(
            _personas.Object,
            _exchanges.Object,
            _ports.Object,
            _settings.Object,
            _selectionStore.Object,
            NullLogger<ExchangeLaunchPlanner>.Instance);
    }

    [Test]
    public async Task ResolveAutoStart_NoFlaggedPersona_ReturnsNull()
    {
        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry>
            {
                new(PublicIdentityId.New(), "Alice", false, 0)
            });

        var plan = await _planner.ResolveAutoStartAsync();

        plan.Should().BeNull("auto-start requires exactly one flagged persona");
    }

    [Test]
    public async Task ResolveAutoStart_TwoFlaggedPersonas_ReturnsNull()
    {
        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry>
            {
                new(PublicIdentityId.New(), "Alice", true, 0),
                new(PublicIdentityId.New(), "Bob", true, 1)
            });

        var plan = await _planner.ResolveAutoStartAsync();

        plan.Should().BeNull("two flagged personas are ambiguous — the gate must decide");
    }

    [Test]
    public async Task ResolveAutoStart_OnePersonaEmptySelection_ReturnsPlanWithNoExchanges()
    {
        var persona = new PersonaDirectoryEntry(PublicIdentityId.New(), "Alice", true, 0);
        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry> { persona });
        _selectionStore
            .Setup(s => s.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());

        var plan = await _planner.ResolveAutoStartAsync();

        plan.Should().NotBeNull();
        plan!.Persona.IdentityId.Should().Be(persona.IdentityId);
        plan.Persona.DisplayName.Should().Be("Alice");
        plan.Exchanges.Should().NotBeNull().And.BeEmpty();
    }

    [Test]
    public async Task ResolveAutoStart_PersistedExchange_YieldsBoundStartedDescriptor()
    {
        var persona = new PersonaDirectoryEntry(PublicIdentityId.New(), "Alice", true, 0);
        var relayId = Guid.NewGuid();
        var entry = new ExchangeDirectoryEntry(
            relayId, "Local Relay", "percolator://127.0.0.1:5102", 5102,
            LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>());
        var lease = new Mock<IPortLease>();
        lease.SetupGet(l => l.Port).Returns(5102);

        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry> { persona });
        _selectionStore
            .Setup(s => s.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { relayId });
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { entry });
        _ports
            .Setup(p => p.AcquireAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lease.Object);
        _settings
            .Setup(s => s.GetAsync(relayId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentityLaunchSettings?)null);
        _settings
            .Setup(s => s.SaveAsync(
                relayId,
                It.Is<IdentityLaunchSettings>(e => e.LastBoundPort == 5102),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _exchanges
            .Setup(e => e.StartSelfHostedEndpointAsync(
                It.IsAny<ExchangeLaunchDescriptor>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int?)5102);

        var plan = await _planner.ResolveAutoStartAsync();

        plan.Should().NotBeNull();
        plan!.Exchanges.Should().ContainSingle(d =>
            d.RelayIdentityId == relayId && d.RequestedPort == 5102);
        lease.Verify(l => l.Dispose(), Times.Never,
            "a successfully resolved lease is owned by the handoff, not the planner");
    }

    [Test]
    public async Task ResolveAutoStart_ExchangePortUnavailable_ReturnsNullExchanges_AndDisposesPriorLeases()
    {
        var persona = new PersonaDirectoryEntry(PublicIdentityId.New(), "Alice", true, 0);
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var entries = new[]
        {
            new ExchangeDirectoryEntry(firstId, "Relay One", "percolator://127.0.0.1:5102", 5102,
                LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>()),
            new ExchangeDirectoryEntry(secondId, "Relay Two", "percolator://127.0.0.1:5104", 5104,
                LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>())
        };
        var firstLease = new Mock<IPortLease>();
        firstLease.SetupGet(l => l.Port).Returns(5102);

        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry> { persona });
        _selectionStore
            .Setup(s => s.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { firstId, secondId });
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(entries);
        _ports
            .Setup(p => p.AcquireAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(firstLease.Object);
        _ports
            .Setup(p => p.AcquireAsync(5104, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IPortLease?)null);
        _settings
            .Setup(s => s.GetAsync(firstId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentityLaunchSettings?)null);
        _settings
            .Setup(s => s.SaveAsync(
                firstId, It.IsAny<IdentityLaunchSettings>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _exchanges
            .Setup(e => e.StartSelfHostedEndpointAsync(
                It.IsAny<ExchangeLaunchDescriptor>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int?)5102);

        var plan = await _planner.ResolveAutoStartAsync();

        plan.Should().NotBeNull();
        plan!.Exchanges.Should().BeNull(
            "a port conflict on any selected exchange must null the whole exchange plan");
        firstLease.Verify(l => l.Dispose(), Times.Once,
            "leases acquired before the conflict must be released, not leaked");
    }

    [Test]
    public async Task ResolveAutoStart_EndpointStartThrows_StillReturnsDescriptor()
    {
        var persona = new PersonaDirectoryEntry(PublicIdentityId.New(), "Alice", true, 0);
        var relayId = Guid.NewGuid();
        var entry = new ExchangeDirectoryEntry(
            relayId, "Local Relay", "percolator://127.0.0.1:5102", 5102,
            LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>());
        var lease = new Mock<IPortLease>();
        lease.SetupGet(l => l.Port).Returns(5102);

        _personas
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry> { persona });
        _selectionStore
            .Setup(s => s.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { relayId });
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { entry });
        _ports
            .Setup(p => p.AcquireAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lease.Object);
        _settings
            .Setup(s => s.GetAsync(relayId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentityLaunchSettings?)null);
        _settings
            .Setup(s => s.SaveAsync(
                relayId, It.IsAny<IdentityLaunchSettings>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _exchanges
            .Setup(e => e.StartSelfHostedEndpointAsync(
                It.IsAny<ExchangeLaunchDescriptor>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("endpoint bind failed"));

        var plan = await _planner.ResolveAutoStartAsync();

        plan.Should().NotBeNull();
        plan!.Exchanges.Should().ContainSingle(
            "endpoint start failure is non-fatal — the shell surfaces the exchange offline");
    }
}
