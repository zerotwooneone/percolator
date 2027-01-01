// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Startup.Services;
using Percolator.Desktop.Features.Startup.ViewModels;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Desktop.Tests.Startup;

[TestFixture]
public sealed class IdentityGateViewModelTests
{
    private IAuthenticatedSession _session = null!;

    private Mock<IPersonaDirectory> _directory = null!;
    private Mock<IExchangeDirectory> _exchanges = null!;
    private Mock<IPortReservationService> _ports = null!;
    private Mock<IDesktopSettingsRepository> _settings = null!;
    private Mock<IExchangeLaunchSelectionStore> _selectionStore = null!;
    private readonly IIdenticonGenerator _identicons = new IdenticonGenerator();
    private Mock<IWindowHandoffCoordinator> _handoff = null!;
    private Mock<IWindowManager> _windows = null!;
    private IdentityGateViewModel _vm = null!;

    [SetUp]
    public void SetUp()
    {
        _session = Mock.Of<IAuthenticatedSession>();
        _directory = new Mock<IPersonaDirectory>(MockBehavior.Strict);
        _exchanges = new Mock<IExchangeDirectory>(MockBehavior.Strict);
        _ports = new Mock<IPortReservationService>(MockBehavior.Strict);
        _settings = new Mock<IDesktopSettingsRepository>(MockBehavior.Strict);
        _selectionStore = new Mock<IExchangeLaunchSelectionStore>(MockBehavior.Strict);
        _selectionStore
            .Setup(s => s.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        _selectionStore
            .Setup(s => s.SaveAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _handoff = new Mock<IWindowHandoffCoordinator>(MockBehavior.Strict);
        _windows = new Mock<IWindowManager>(MockBehavior.Strict);

        // Defaults exercised by every LoadAsync/launch — individual tests override.
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ExchangeDirectoryEntry>());
        _exchanges
            .Setup(e => e.ProvisionLinkedMailboxesAsync(
                It.IsAny<IEnumerable<PublicIdentityId>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());
        _exchanges
            .Setup(e => e.StartSelfHostedEndpointAsync(
                It.IsAny<ExchangeLaunchDescriptor>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((int?)5102);
        _settings
            .Setup(s => s.GetAppSettingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        _settings
            .Setup(s => s.SetAppSettingAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _vm = new IdentityGateViewModel(
            _directory.Object,
            _exchanges.Object,
            _ports.Object,
            _settings.Object,
            _selectionStore.Object,
            _identicons,
            _handoff.Object,
            _windows.Object,
            NullLogger<IdentityGateViewModel>.Instance);
    }

    [TearDown]
    public async Task TearDown()
    {
        _vm.Dispose();
        await _session.DisposeAsync();
    }

    // The synchronized view implements both IList and IList<T>; go through the generic
    // interface so Count/indexer are unambiguous.
    private IList<SelectablePersonaModel> Personas =>
        (IList<SelectablePersonaModel>)_vm.Personas;

    private IList<ExchangeTileViewModel> Exchanges =>
        (IList<ExchangeTileViewModel>)_vm.Exchanges;


    private static PersonaDirectoryEntry Entry(
        string name, bool autoStart = false) =>
        new(PublicIdentityId.New(), name, autoStart, 0);

    private void ArrangeDirectory(params PersonaDirectoryEntry[] entries) =>
        _directory
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaDirectoryEntry>(entries));

    [Test]
    public async Task LoadAsync_PopulatesPersonas_WithoutProbingPorts()
    {
        var entry = Entry("Alice");
        ArrangeDirectory(entry);

        await _vm.LoadAsync(_session);

        Personas.Count.Should().Be(1);
        Personas[0].DisplayName.Should().Be("Alice");
        _vm.HasPersonas.Should().BeTrue();
        _vm.HasEmptyState.Should().BeFalse();
        _vm.IsLoading.Should().BeFalse();

        _ports.Verify(p => p.ProbeAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never,
            "personas bind no local port — probing stays exclusive to self-hosted exchanges");
    }

    [Test]
    public async Task LoadAsync_EmptyDirectory_ShowsEmptyState()
    {
        ArrangeDirectory();

        await _vm.LoadAsync(_session);

        _vm.HasPersonas.Should().BeFalse();
        _vm.HasEmptyState.Should().BeTrue();
        Personas.Count.Should().Be(0);
    }

    [Test]
    public async Task LoadAsync_SinglePersona_IsPreselectedForLaunch()
    {
        ArrangeDirectory(Entry("Alice"));

        await _vm.LoadAsync(_session);

        Personas[0].IsSelected.Should().BeTrue(
            "a one-persona vault should land ready to launch, not waiting for a click");
        _vm.LaunchPersonasCommand.CanExecute(null).Should().BeTrue();
    }

    [Test]
    public async Task LoadAsync_RememberedLastActivePersona_IsPreselected()
    {
        var alice = Entry("Alice");
        var bob = Entry("Bob");
        ArrangeDirectory(alice, bob);
        _settings
            .Setup(s => s.GetAppSettingAsync(
                VaultSettingKeys.LastActiveIdentityId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(bob.IdentityId.Value.ToString("N"));

        await _vm.LoadAsync(_session);

        Personas[0].IsSelected.Should().BeFalse();
        Personas[1].IsSelected.Should().BeTrue(
            "the last launched persona is pre-checked on the next gate visit");
    }

    [Test]
    public async Task LaunchPersonas_TransitionsDescriptors_ProvisionsMailboxes_AndCompletesOnboarding()
    {
        var entry = Entry("Alice");
        ArrangeDirectory(entry, Entry("Bob"));
        await _vm.LoadAsync(_session);

        var card = Personas[0];
        _handoff
            .Setup(h => h.TransitionToMainShellAsync(
                _session,
                It.Is<IReadOnlyList<PersonaLaunchDescriptor>>(l =>
                    l.Count == 1 && l[0].IdentityId == entry.IdentityId && l[0].DisplayName == "Alice"),
                It.Is<IReadOnlyList<ExchangeLaunchDescriptor>>(l => l.Count == 0),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _vm.LaunchPersonasCommand.CanExecute(null).Should().BeFalse(
            "with several personas and no remembered choice, launch stays disabled until one is checked");
        card.IsSelected = true;

        await _vm.LaunchPersonasCommand.ExecuteAsync(null);

        _handoff.Verify(
            h => h.TransitionToMainShellAsync(
                _session,
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _exchanges.Verify(
            e => e.ProvisionLinkedMailboxesAsync(
                It.Is<IEnumerable<PublicIdentityId>>(ids => ids.Contains(entry.IdentityId)),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _settings.Verify(
            s => s.SetAppSettingAsync(
                VaultSettingKeys.OnboardingCompleted, VaultSettingKeys.FlagSetValue, It.IsAny<CancellationToken>()),
            Times.Once);
        _settings.Verify(
            s => s.SetAppSettingAsync(
                VaultSettingKeys.LastActiveIdentityId,
                entry.IdentityId.Value.ToString("N"),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "a single-persona launch remembers the choice for next visit's pre-select");
        _ports.Verify(p => p.AcquireAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never,
            "personas lease no sockets — only selected self-hosted exchanges do");
    }

    [Test]
    public async Task LaunchPersonas_ExchangeLeaseLandsOnOtherPort_SurfacesRecoveryBanner()
    {
        ArrangeDirectory(Entry("Alice"));

        var relayId = Guid.NewGuid();
        var exchangeEntry = new ExchangeDirectoryEntry(
            relayId, "Local Relay", "percolator://127.0.0.1:5102", 5102, LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>());
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { exchangeEntry });
        _ports
            .Setup(p => p.ProbeAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PortProbeResult(PortProbeStatus.Ready, 5102));
        await _vm.LoadAsync(_session);

        var tile = Exchanges[0];
        var lease = new Mock<IPortLease>();
        lease.SetupGet(l => l.Port).Returns(5103);
        _ports
            .Setup(p => p.AcquireAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lease.Object);
        _settings
            .Setup(s => s.GetAsync(relayId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentityLaunchSettings?)null);
        _settings
            .Setup(s => s.SaveAsync(
                It.IsAny<Guid>(), It.IsAny<IdentityLaunchSettings>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _handoff
            .Setup(h => h.TransitionToMainShellAsync(
                _session,
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.Is<IReadOnlyList<ExchangeLaunchDescriptor>>(l => l.Count == 1 && l[0].RequestedPort == 5103),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        tile.IsSelectedForLaunch = true;
        await _vm.LaunchPersonasCommand.ExecuteAsync(null);

        tile.EffectivePort.Should().Be(5103);
        tile.PortStatus.Should().Be(PortStatus.AutoSelected);
        _vm.BannerMessage.Should().NotBeNullOrEmpty(
            "a port claimed between probe and launch must surface an inline recovery banner");
        _settings.Verify(
            s => s.SaveAsync(
                relayId,
                It.Is<IdentityLaunchSettings>(e => e.LastBoundPort == 5103),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task LaunchPersonas_ExchangeLeaseFails_MarksUnavailable_WithoutTransition()
    {
        ArrangeDirectory(Entry("Alice"));

        var exchangeEntry = new ExchangeDirectoryEntry(
            Guid.NewGuid(), "Local Relay", "percolator://127.0.0.1:5102", 5102, LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>());
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { exchangeEntry });
        _ports
            .Setup(p => p.ProbeAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PortProbeResult(PortProbeStatus.Ready, 5102));
        await _vm.LoadAsync(_session);

        var tile = Exchanges[0];
        _ports
            .Setup(p => p.AcquireAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IPortLease?)null);

        tile.IsSelectedForLaunch = true;
        await _vm.LaunchPersonasCommand.ExecuteAsync(null);

        tile.PortStatus.Should().Be(PortStatus.Unavailable);
        _vm.BannerMessage.Should().NotBeNullOrEmpty();
        _handoff.Verify(
            h => h.TransitionToMainShellAsync(
                It.IsAny<IAuthenticatedSession>(),
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        _vm.LaunchPersonasCommand.CanExecute(null).Should().BeFalse(
            "unresolved conflicts must keep the launch button disabled");
    }

    [Test]
    public async Task AutoStartToggle_OnSingleSelection_PersistsFlag()
    {
        var entry = Entry("Alice");
        ArrangeDirectory(entry);
        await _vm.LoadAsync(_session);

        _settings
            .Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<(PublicIdentityId, IdentityLaunchSettings)>
            {
                (entry.IdentityId, new IdentityLaunchSettings(5100, null, false, 0))
            });
        var saves = new List<(Guid IdentityId, IdentityLaunchSettings Settings)>();
        _settings
            .Setup(s => s.SaveAsync(
                It.IsAny<Guid>(), It.IsAny<IdentityLaunchSettings>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, IdentityLaunchSettings, CancellationToken>((id, s, _) => saves.Add((id, s)))
            .Returns(Task.CompletedTask);

        Personas[0].IsSelected = true;
        _vm.IsAutoStartApplicable.Should().BeTrue();
        _vm.AutoStartRequested = true;

        // The persist pipeline is async (ObservePropertyChanged → SelectAwait) — wait for the
        // condition rather than a fixed delay.
        SpinWait.SpinUntil(
                () => saves.Any(e => e.IdentityId == entry.IdentityId.Value && e.Settings.AutoStart),
                TimeSpan.FromSeconds(5))
            .Should().BeTrue(
                "the single-persona auto-start checkbox must persist through the settings store");
        saves.Count(e => e.IdentityId == entry.IdentityId.Value && e.Settings.AutoStart).Should().Be(1);
    }

    [Test]
    public async Task DeletePersona_Confirmed_ShredsAndRemovesCard()
    {
        var entry = Entry("Alice");
        ArrangeDirectory(entry);
        await _vm.LoadAsync(_session);

        var card = Personas[0];
        _windows
            .Setup(w => w.ShowDialogAsync<DeletePersonaDialogViewModel, string, bool>(
                card.DisplayName,
                It.IsAny<Avalonia.Controls.Window?>()))
            .ReturnsAsync(true);
        _directory
            .Setup(d => d.ShredAndDeleteAsync(
                It.Is<PublicIdentityId>(id => id == entry.IdentityId),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await _vm.DeletePersonaCommand.ExecuteAsync(card);

        _directory.Verify(
            d => d.ShredAndDeleteAsync(
                It.Is<PublicIdentityId>(id => id == entry.IdentityId),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "deletion must shred the key material, profile, and settings atomically");
        Personas.Count.Should().Be(0);
        _vm.HasEmptyState.Should().BeTrue();
    }

    [Test]
    public async Task LaunchPersonas_SecondExchangeAcquireFails_DisposesEarlierLease_WithoutTransition()
    {
        ArrangeDirectory(Entry("Alice"));

        var first = new ExchangeDirectoryEntry(
            Guid.NewGuid(), "Relay One", "percolator://127.0.0.1:5102", 5102, LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>());
        var second = new ExchangeDirectoryEntry(
            Guid.NewGuid(), "Relay Two", "percolator://127.0.0.1:5104", 5104, LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>());
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { first, second });
        _ports
            .Setup(p => p.ProbeAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PortProbeResult(PortProbeStatus.Ready, 5102));
        _ports
            .Setup(p => p.ProbeAsync(5104, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PortProbeResult(PortProbeStatus.Ready, 5104));
        await _vm.LoadAsync(_session);

        var firstTile = Exchanges[0];
        var secondTile = Exchanges[1];
        var firstLease = new Mock<IPortLease>();
        firstLease.SetupGet(l => l.Port).Returns(5102);
        _ports
            .Setup(p => p.AcquireAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(firstLease.Object);
        _ports
            .Setup(p => p.AcquireAsync(5104, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IPortLease?)null);
        _settings
            .Setup(s => s.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentityLaunchSettings?)null);
        _settings
            .Setup(s => s.SaveAsync(
                It.IsAny<Guid>(), It.IsAny<IdentityLaunchSettings>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        firstTile.IsSelectedForLaunch = true;
        secondTile.IsSelectedForLaunch = true;
        await _vm.LaunchPersonasCommand.ExecuteAsync(null);

        firstLease.Verify(l => l.Dispose(), Times.Once,
            "a lease acquired for an exchange that cannot launch must be released");
        secondTile.PortStatus.Should().Be(PortStatus.Unavailable);
        _handoff.Verify(
            h => h.TransitionToMainShellAsync(
                It.IsAny<IAuthenticatedSession>(),
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task LaunchPersonas_HandoffThrows_DisposesAcquiredExchangeLease()
    {
        ArrangeDirectory(Entry("Alice"));

        var exchangeEntry = new ExchangeDirectoryEntry(
            Guid.NewGuid(), "Local Relay", "percolator://127.0.0.1:5102", 5102, LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>());
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { exchangeEntry });
        _ports
            .Setup(p => p.ProbeAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PortProbeResult(PortProbeStatus.Ready, 5102));
        await _vm.LoadAsync(_session);

        var lease = new Mock<IPortLease>();
        lease.SetupGet(l => l.Port).Returns(5102);
        _ports
            .Setup(p => p.AcquireAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lease.Object);
        _settings
            .Setup(s => s.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentityLaunchSettings?)null);
        _settings
            .Setup(s => s.SaveAsync(
                It.IsAny<Guid>(), It.IsAny<IdentityLaunchSettings>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _handoff
            .Setup(h => h.TransitionToMainShellAsync(
                It.IsAny<IAuthenticatedSession>(),
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated handoff failure"));

        Exchanges[0].IsSelectedForLaunch = true;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _vm.LaunchPersonasCommand.ExecuteAsync(null));
        lease.Verify(l => l.Dispose(), Times.Once,
            "a failed handoff must release leases so no bound socket lingers (stealth invariant)");
    }

    [Test]
    public async Task AutoStartToggle_ClearsFlagOnOtherPersonas()
    {
        var alice = Entry("Alice");
        var bob = Entry("Bob");
        ArrangeDirectory(alice, bob);
        await _vm.LoadAsync(_session);

        _settings
            .Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<(PublicIdentityId, IdentityLaunchSettings)>
            {
                (alice.IdentityId, new IdentityLaunchSettings(5100, null, false, 0)),
                (bob.IdentityId, new IdentityLaunchSettings(5101, null, true, 1)) // Bob already auto-starts
            });
        var saves = new List<(Guid IdentityId, IdentityLaunchSettings Settings)>();
        _settings
            .Setup(s => s.SaveAsync(
                It.IsAny<Guid>(), It.IsAny<IdentityLaunchSettings>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, IdentityLaunchSettings, CancellationToken>((id, s, _) => saves.Add((id, s)))
            .Returns(Task.CompletedTask);

        Personas[0].IsSelected = true; // Alice is the single selection
        _vm.AutoStartRequested = true;

        SpinWait.SpinUntil(
                () => saves.Any(e => e.IdentityId == bob.IdentityId.Value && !e.Settings.AutoStart),
                TimeSpan.FromSeconds(5))
            .Should().BeTrue(
                "enabling auto-start on one persona must clear the flag on all others (single-flag invariant)");
        saves.Any(e => e.IdentityId == alice.IdentityId.Value && e.Settings.AutoStart).Should().BeTrue();
    }

    [Test]
    public async Task CreatePersona_Confirmed_AddsSelectedCard()
    {
        ArrangeDirectory(); // start from empty-vault state
        await _vm.LoadAsync(_session);

        var identityId = PublicIdentityId.New();
        var created = new PersonaDirectoryEntry(identityId, "Bob", false, 0);
        _windows
            .Setup(w => w.ShowDialogAsync<CreatePersonaDialogViewModel, PersonaEditorInput, PersonaEditorResult?>(
                It.IsAny<PersonaEditorInput>(),
                It.IsAny<Avalonia.Controls.Window?>()))
            .ReturnsAsync(new PersonaEditorResult(identityId, "Bob", 5100));
        _directory
            .Setup(d => d.CreateAsync(
                It.Is<PublicIdentityId>(id => id == identityId),
                "Bob",
                It.IsAny<string?>(),
                It.IsAny<byte[]?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(created);

        await _vm.CreatePersonaCommand.ExecuteAsync(null);

        _directory.Verify(
            d => d.CreateAsync(
                It.Is<PublicIdentityId>(id => id == identityId),
                "Bob",
                It.IsAny<string?>(),
                It.IsAny<byte[]?>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        Personas.Count.Should().Be(1);
        Personas[0].IsSelected.Should().BeTrue("a newly created persona is pre-selected for launch");
        _vm.HasEmptyState.Should().BeFalse();
        _ports.Verify(p => p.ProbeAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task CreateExchange_ProbesNextAvailablePort_PassesToDialog()
    {
        var alice = Entry("Alice");
        ArrangeDirectory(alice);
        await _vm.LoadAsync(_session);

        ExchangeCreationInput? capturedInput = null;
        _ports
            .Setup(p => p.ProbeNextAvailableAsync(
                ExchangeDirectoryService.DefaultPreferredPort,
                It.Is<IReadOnlyCollection<int>?>(c => c == null || !c.Contains(5100)),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PortProbeResult(PortProbeStatus.AutoSelected, 5101));

        _windows
            .Setup(w => w.ShowDialogAsync<ExchangeCreationViewModel, ExchangeCreationInput, ExchangeCreationResult?>(
                It.IsAny<ExchangeCreationInput>(),
                It.IsAny<Avalonia.Controls.Window?>()))
            .Callback<ExchangeCreationInput, Avalonia.Controls.Window?>((input, _) => capturedInput = input)
            .ReturnsAsync((ExchangeCreationResult?)null);

        await _vm.CreateExchangeCommand.ExecuteAsync(null);

        capturedInput.Should().NotBeNull();
        capturedInput!.InitialPreferredPort.Should().Be(5101, "probed available port must be forwarded to the exchange creation dialog");
    }

    [Test]
    public async Task LoadAsync_OnlyAddsSelfHostedExchangesToExchangesList()
    {
        var alice = Entry("Alice");
        ArrangeDirectory(alice);

        var selfHosted = new ExchangeDirectoryEntry(
            Guid.NewGuid(), "Local Relay", "percolator://127.0.0.1:5102", 5102, LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>());
        var remote = new ExchangeDirectoryEntry(
            Guid.NewGuid(), "Remote Relay", "percolator://remote.example.com:5102", 5102, LastBoundPort: null, IsSelfHosted: false, Array.Empty<Guid>());

        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { selfHosted, remote });

        _ports
            .Setup(p => p.ProbeAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PortProbeResult(PortProbeStatus.Ready, 5102));

        await _vm.LoadAsync(_session);

        Exchanges.Count.Should().Be(1);
        Exchanges[0].DisplayName.Should().Be("Local Relay");
        Exchanges[0].IsSelfHosted.Should().BeTrue();
    }

    [Test]
    public async Task LoadAsync_RestoresPersistedExchangeSelection()
    {
        ArrangeDirectory(Entry("Alice"));

        var selectedId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                GateExchangeFixtures.SelfHosted(selectedId),
                GateExchangeFixtures.SelfHosted(otherId, 5104, "Relay Two")
            });
        _ports
            .Setup(p => p.ProbeAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int port, CancellationToken _) => new PortProbeResult(PortProbeStatus.Ready, port));
        _selectionStore
            .Setup(s => s.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { selectedId });

        await _vm.LoadAsync(_session);

        Exchanges.Count.Should().Be(2);
        Exchanges[0].IsSelectedForLaunch.Should().BeTrue("the persisted relay id restores its launch selection");
        Exchanges[1].IsSelectedForLaunch.Should().BeFalse();
    }

    [Test]
    public async Task LoadAsync_StalePersistedExchangeId_IsSkipped()
    {
        ArrangeDirectory(Entry("Alice"));

        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { GateExchangeFixtures.SelfHosted(Guid.NewGuid()) });
        _ports
            .Setup(p => p.ProbeAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int port, CancellationToken _) => new PortProbeResult(PortProbeStatus.Ready, port));
        _selectionStore
            .Setup(s => s.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { Guid.NewGuid() });

        await _vm.LoadAsync(_session);

        Exchanges[0].IsSelectedForLaunch.Should().BeFalse(
            "a persisted id with no matching exchange in the directory must be ignored");
    }

    [Test]
    public async Task LaunchPersonas_PersistsSelectedExchangeIds()
    {
        ArrangeDirectory(Entry("Alice"));

        var selectedId = Guid.NewGuid();
        _exchanges
            .Setup(e => e.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                GateExchangeFixtures.SelfHosted(selectedId),
                GateExchangeFixtures.SelfHosted(Guid.NewGuid(), 5104, "Relay Two")
            });
        _ports
            .Setup(p => p.ProbeAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int port, CancellationToken _) => new PortProbeResult(PortProbeStatus.Ready, port));
        await _vm.LoadAsync(_session);

        var lease = new Mock<IPortLease>();
        lease.SetupGet(l => l.Port).Returns(5102);
        _ports
            .Setup(p => p.AcquireAsync(5102, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lease.Object);
        _settings
            .Setup(s => s.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentityLaunchSettings?)null);
        _settings
            .Setup(s => s.SaveAsync(
                It.IsAny<Guid>(), It.IsAny<IdentityLaunchSettings>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _handoff
            .Setup(h => h.TransitionToMainShellAsync(
                _session,
                It.IsAny<IReadOnlyList<PersonaLaunchDescriptor>>(),
                It.IsAny<IReadOnlyList<ExchangeLaunchDescriptor>>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        Exchanges[0].IsSelectedForLaunch = true;
        await _vm.LaunchPersonasCommand.ExecuteAsync(null);

        _selectionStore.Verify(
            s => s.SaveAsync(
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(selectedId)),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "the launch selection must persist so the next gate visit restores it");
    }

    [Test]
    public async Task AutoStartToggle_LeavesPersistedExchangeSelectionUntouched()
    {
        var entry = Entry("Alice");
        ArrangeDirectory(entry);
        _settings
            .Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<(PublicIdentityId IdentityId, IdentityLaunchSettings Settings)>
            {
                (entry.IdentityId, new IdentityLaunchSettings(5100, null, false, 0))
            });
        _settings
            .Setup(s => s.SaveAsync(
                It.IsAny<Guid>(), It.IsAny<IdentityLaunchSettings>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        await _vm.LoadAsync(_session);

        Personas[0].IsSelected = true;
        _vm.AutoStartRequested = true;

        // The persist pipeline is async — give it a window to run before asserting it
        // never touched the exchange selection key.
        SpinWait.SpinUntil(
                () => _settings.Invocations.Any(i => i.Method.Name == nameof(IDesktopSettingsRepository.SaveAsync)),
                TimeSpan.FromSeconds(5))
            .Should().BeTrue("the auto-start write must still persist the persona row");
        _selectionStore.Verify(
            s => s.SaveAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "the auto-start write path must not clobber the exchange selection key");
    }
}

internal static class GateExchangeFixtures
{
    public static ExchangeDirectoryEntry SelfHosted(Guid relayId, int port = 5102, string name = "Local Relay") =>
        new(relayId, name, $"percolator://127.0.0.1:{port}", port, LastBoundPort: null, IsSelfHosted: true, Array.Empty<Guid>());
}
