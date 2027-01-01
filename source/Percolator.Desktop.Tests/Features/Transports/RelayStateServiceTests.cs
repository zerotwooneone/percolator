// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Transports;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using R3;

[TestFixture]
public sealed class RelayStateServiceTests
{
    private Mock<IPersonaRelayQueryService> _queryServiceMock = null!;
    private Mock<IRelayDirectory> _directoryMock = null!;
    private Mock<IRelayMailboxProvisioner> _provisionerMock = null!;
    private Mock<ICurrentPersonaService> _currentPersonaMock = null!;
    private ShellNavigationStateService _navigationService = null!;
    private Subject<ActivePersonaModel?> _currentPersonaChanged = null!;
    private PublicIdentityId _personaId;
    private ActivePersonaModel _personaModel = null!;

    [SetUp]
    public void SetUp()
    {
        _queryServiceMock = new Mock<IPersonaRelayQueryService>();
        _directoryMock = new Mock<IRelayDirectory>();
        _provisionerMock = new Mock<IRelayMailboxProvisioner>();
        _currentPersonaMock = new Mock<ICurrentPersonaService>();
        _navigationService = new ShellNavigationStateService(new Percolator.Infrastructure.Events.InMemoryEventBus(NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance), NullLogger<ShellNavigationStateService>.Instance);
        _currentPersonaChanged = new Subject<ActivePersonaModel?>();

        _personaId = PublicIdentityId.New();
        _personaModel = new ActivePersonaModel(_personaId, "Alice");

        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns(_personaModel);
        _currentPersonaMock.SetupGet(p => p.CurrentPersonaChanged).Returns(_currentPersonaChanged);

        _directoryMock
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RelayDirectoryEntry>());

        _provisionerMock
            .Setup(p => p.ProbeRelayIdentityAsync(It.IsAny<RelayEndpoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<Percolator.Domain.Identities.ValueObjects.IdentityKey>.Success(
                Percolator.Domain.Identities.ValueObjects.IdentityKey.FromSpan(
                    System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))));

        _directoryMock
            .Setup(d => d.RegisterRemoteRelayAsync(It.IsAny<RelayEndpoint>(), It.IsAny<Percolator.Domain.Identities.ValueObjects.IdentityKey>(), It.IsAny<CertificatePin?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RelayEndpoint ep, Percolator.Domain.Identities.ValueObjects.IdentityKey key, CertificatePin? pin, CancellationToken ct) =>
                DomainResult<RelayDirectoryEntry>.Success(new RelayDirectoryEntry(Percolator.Domain.Delivery.Model.RelayRegistration.DeriveRelayIdentityId(key), ep.Host, ep, false, new[] { _personaId })));

        _directoryMock
            .Setup(d => d.LinkIdentityAsync(It.IsAny<PublicIdentityId>(), It.IsAny<PublicIdentityId>(), It.IsAny<Percolator.Domain.Identities.ValueObjects.DeviceId>(), It.IsAny<DrainToken?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<RelayMailboxBinding>.Failure(new DomainError("MOCK", "mock binding")));
    }

    [TearDown]
    public void TearDown()
    {
        _currentPersonaChanged.Dispose();
        _navigationService.Dispose();
    }

    private RelayStateService CreateService(
        IDesktopSettingsRepository? settings = null,
        Percolator.PluginSdk.Events.IEventSubscriber? eventSubscriber = null)
    {
        return new RelayStateService(
            _queryServiceMock.Object,
            _directoryMock.Object,
            _provisionerMock.Object,
            _currentPersonaMock.Object,
            _navigationService,
            eventSubscriber ?? Mock.Of<Percolator.PluginSdk.Events.IEventSubscriber>(),
            settings ?? Mock.Of<IDesktopSettingsRepository>(),
            NullLogger<RelayStateService>.Instance);
    }

    private sealed class RecordingSettingsRepository : IDesktopSettingsRepository
    {
        public readonly Dictionary<string, string> AppSettings = new();

        public Task<IdentityLaunchSettings?> GetAsync(Guid identityId, CancellationToken ct = default) =>
            Task.FromResult<IdentityLaunchSettings?>(null);

        public Task<IReadOnlyList<(PublicIdentityId IdentityId, IdentityLaunchSettings Settings)>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(PublicIdentityId, IdentityLaunchSettings)>>(Array.Empty<(PublicIdentityId, IdentityLaunchSettings)>());

        public Task SaveAsync(Guid identityId, IdentityLaunchSettings settings, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteAsync(Guid identityId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<string?> GetAppSettingAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(AppSettings.TryGetValue(key, out var value) ? value : (string?)null);

        public Task SetAppSettingAsync(string key, string value, CancellationToken ct = default)
        {
            AppSettings[key] = value;
            return Task.CompletedTask;
        }
    }

    private void SeedLinks(params (PublicIdentityId Id, string Name)[] relays)
    {
        _queryServiceMock
            .Setup(q => q.GetRelayLinksForPersonaAsync(_personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(relays
                .Select(r => new PersonaRelayLinkReadModel(
                    r.Id, r.Name, RelayEndpoint.Parse($"percolator://{r.Name}.test"), false, RelayBindingStatus.Active))
                .ToList());
    }

    private static PersonaRelayLayoutDto? ReadLayout(RecordingSettingsRepository settings, PublicIdentityId personaId) =>
        settings.AppSettings.TryGetValue(SidebarLayoutKeys.Relays(personaId), out var json)
            ? JsonSerializer.Deserialize<PersonaRelayLayoutDto>(json)
            : null;

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var logger = NullLogger<RelayStateService>.Instance;

        var settings = Mock.Of<IDesktopSettingsRepository>();
        Action act1 = () => new RelayStateService(null!, _directoryMock.Object, _provisionerMock.Object, _currentPersonaMock.Object, _navigationService, Mock.Of<Percolator.PluginSdk.Events.IEventSubscriber>(), settings, logger);
        Action act2 = () => new RelayStateService(_queryServiceMock.Object, null!, _provisionerMock.Object, _currentPersonaMock.Object, _navigationService, Mock.Of<Percolator.PluginSdk.Events.IEventSubscriber>(), settings, logger);
        Action act3 = () => new RelayStateService(_queryServiceMock.Object, _directoryMock.Object, null!, _currentPersonaMock.Object, _navigationService, Mock.Of<Percolator.PluginSdk.Events.IEventSubscriber>(), settings, logger);
        Action act4 = () => new RelayStateService(_queryServiceMock.Object, _directoryMock.Object, _provisionerMock.Object, null!, _navigationService, Mock.Of<Percolator.PluginSdk.Events.IEventSubscriber>(), settings, logger);
        Action act5 = () => new RelayStateService(_queryServiceMock.Object, _directoryMock.Object, _provisionerMock.Object, _currentPersonaMock.Object, null!, Mock.Of<Percolator.PluginSdk.Events.IEventSubscriber>(), settings, logger);
        Action act6 = () => new RelayStateService(_queryServiceMock.Object, _directoryMock.Object, _provisionerMock.Object, _currentPersonaMock.Object, _navigationService, null!, settings, logger);
        Action act7 = () => new RelayStateService(_queryServiceMock.Object, _directoryMock.Object, _provisionerMock.Object, _currentPersonaMock.Object, _navigationService, Mock.Of<Percolator.PluginSdk.Events.IEventSubscriber>(), settings, null!);
        Action act8 = () => new RelayStateService(_queryServiceMock.Object, _directoryMock.Object, _provisionerMock.Object, _currentPersonaMock.Object, _navigationService, null!, settings, logger);

        act1.Should().Throw<ArgumentNullException>();
        act2.Should().Throw<ArgumentNullException>();
        act3.Should().Throw<ArgumentNullException>();
        act4.Should().Throw<ArgumentNullException>();
        act5.Should().Throw<ArgumentNullException>();
        act6.Should().Throw<ArgumentNullException>();
        act7.Should().Throw<ArgumentNullException>();
        act8.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public async Task LoadRelaysForPersonaAsync_PopulatesRelaysCollection()
    {
        var relayId = PublicIdentityId.New();
        var ep = RelayEndpoint.Parse("percolator://relay1.percolator.net");
        var link = new PersonaRelayLinkReadModel(
            relayId, "Primary Post Office", ep, false, RelayBindingStatus.Active);

        _queryServiceMock
            .Setup(q => q.GetRelayLinksForPersonaAsync(_personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaRelayLinkReadModel> { link });

        using var service = CreateService();
        await service.LoadRelaysForPersonaAsync(_personaId);

        service.Relays.Should().ContainSingle();
        var item = service.Relays.First();
        item.RelayIdentityId.Should().Be(relayId);
        item.Endpoint.Should().Be(ep);
        item.DisplayName.Should().Be("Primary Post Office");
    }

    [Test]
    public async Task LoadRelaysForPersonaAsync_DuplicateLinkRowsForOneRelay_ProduceSingleTile()
    {
        var relayId = PublicIdentityId.New();
        var ep = RelayEndpoint.Parse("percolator://relay.dup.test");
        // Two binding rows for the same RelayIdentityId (e.g. duplicate device bindings) —
        // the Inactive row is listed first to prove Active is preferred.
        _queryServiceMock
            .Setup(q => q.GetRelayLinksForPersonaAsync(_personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaRelayLinkReadModel>
            {
                new(relayId, "Dup Relay", ep, false, RelayBindingStatus.Inactive),
                new(relayId, "Dup Relay", ep, false, RelayBindingStatus.Active)
            });

        using var service = CreateService();
        await service.LoadRelaysForPersonaAsync(_personaId);

        service.Relays.Should().ContainSingle();
        service.Relays.First().RelayIdentityId.Should().Be(relayId);
        service.Relays.First().Status.Should().Be(RelayConnectionStatus.Connected);
    }

    [Test]
    public async Task LoadRelaysForPersonaAsync_TwoDistinctRelayIdsAtSameEndpoint_ShowBothTiles()
    {
        // A re-keyed relay registers a second RelayIdentityId at the same host:port.
        // Both tiles must render so the user can identify and remove the stale registration.
        var idA = PublicIdentityId.New();
        var idB = PublicIdentityId.New();
        var ep = RelayEndpoint.Parse("percolator://rekeyed.relay.test");
        _queryServiceMock
            .Setup(q => q.GetRelayLinksForPersonaAsync(_personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaRelayLinkReadModel>
            {
                new(idA, "Relay Old Key", ep, false, RelayBindingStatus.Active),
                new(idB, "Relay New Key", ep, false, RelayBindingStatus.Active)
            });

        using var service = CreateService();
        await service.LoadRelaysForPersonaAsync(_personaId);

        service.Relays.Should().HaveCount(2);
        service.Relays.Select(r => r.RelayIdentityId).Should().BeEquivalentTo(new[] { idA, idB });
    }

    [Test]
    public async Task AddRelayAsync_RegistersRelayAndAddsToCollectionImmediately()
    {
        using var service = CreateService();

        var endpoint = RelayEndpoint.Parse("percolator://new-relay.org");
        var result = await service.AddRelayAsync(_personaId, endpoint, friendlyName: "My New Relay");

        result.Should().NotBeNull();
        result.Endpoint.Should().Be(endpoint);
        result.DisplayName.Should().Be("My New Relay");

        service.Relays.Should().ContainSingle(r => r.Endpoint == endpoint);
        var added = service.Relays.First(r => r.Endpoint == endpoint);
        added.RelayIdentityId.Should().Be(result.RelayIdentityId);
        added.DisplayName.Should().Be("My New Relay");
    }

    [Test]
    public async Task UpdateRelayStatus_UpdatesLiveStatusAndLatency()
    {
        using var service = CreateService();
        var endpoint = RelayEndpoint.Parse("percolator://relay.org");
        var added = await service.AddRelayAsync(_personaId, endpoint);

        service.UpdateRelayStatus(added.RelayIdentityId, RelayConnectionStatus.Connected, latencyMs: 42);

        var item = service.Relays.First(r => r.RelayIdentityId == added.RelayIdentityId);
        item.Status.Should().Be(RelayConnectionStatus.Connected);
        item.LatencyMs.Should().Be(42);
    }

    [Test]
    public async Task LoadRelaysForPersonaAsync_ReconcilesPersistedRailLayout()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        var c = PublicIdentityId.New();
        var d = PublicIdentityId.New();
        var folderId = Guid.NewGuid();
        // Persisted order wants folder{b,c} then a; newly linked d has no slot and appends last.
        var layout = new PersonaRelayLayoutDto(new[]
        {
            new RelayRailSlotDto(RelayRailSlotKind.Folder, null, folderId, "Work", true, new List<Guid> { b.Value, c.Value }),
            new RelayRailSlotDto(RelayRailSlotKind.Relay, a.Value, null, null, false, null),
        });
        settings.AppSettings[SidebarLayoutKeys.Relays(_personaId)] = JsonSerializer.Serialize(layout);
        SeedLinks((a, "A"), (b, "B"), (c, "C"), (d, "D"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);

        var rail = service.RailItems.ToList();
        rail.Should().HaveCount(3);
        var folder = rail[0].Should().BeOfType<RelayFolderModel>().Which;
        folder.FolderId.Should().Be(RelayFolderId.FromGuid(folderId));
        folder.Name.Should().Be("Work");
        folder.IsExpanded.Should().BeTrue();
        folder.Relays.Select(r => r.RelayIdentityId).Should().Equal(b, c);
        rail[1].Should().BeOfType<RelayChannelModel>().Which.RelayIdentityId.Should().Be(a);
        rail[2].Should().BeOfType<RelayChannelModel>().Which.RelayIdentityId.Should().Be(d);
        // The flat lookup list stays in rail display order.
        service.Relays.Select(r => r.RelayIdentityId).Should().Equal(b, c, a, d);
    }

    [Test]
    public async Task LoadRelaysForPersonaAsync_PrunesUnlinkedRelaysAndDissolvesEmptyFolders()
    {
        var settings = new RecordingSettingsRepository();
        var live = PublicIdentityId.New();
        var ghost1 = PublicIdentityId.New();
        var ghost2 = PublicIdentityId.New();
        var layout = new PersonaRelayLayoutDto(new[]
        {
            new RelayRailSlotDto(RelayRailSlotKind.Folder, null, Guid.NewGuid(), "Ghosts", true, new List<Guid> { ghost1.Value, ghost2.Value }),
            new RelayRailSlotDto(RelayRailSlotKind.Relay, ghost1.Value, null, null, false, null),
            new RelayRailSlotDto(RelayRailSlotKind.Relay, live.Value, null, null, false, null),
        });
        settings.AppSettings[SidebarLayoutKeys.Relays(_personaId)] = JsonSerializer.Serialize(layout);
        SeedLinks((live, "Live"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);

        var rail = service.RailItems.ToList();
        rail.Should().ContainSingle();
        rail[0].Should().BeOfType<RelayChannelModel>().Which.RelayIdentityId.Should().Be(live);
    }

    [Test]
    public async Task GroupRelaysIntoFolderAsync_GroupsBothRelaysAndPersists()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);

        var folderId = await service.GroupRelaysIntoFolderAsync(_personaId, a, b, "Ops");

        folderId.IsValid.Should().BeTrue();
        var rail = service.RailItems.ToList();
        rail.Should().ContainSingle();
        var folder = rail[0].Should().BeOfType<RelayFolderModel>().Which;
        folder.FolderId.Should().Be(folderId);
        folder.Name.Should().Be("Ops");
        folder.IsExpanded.Should().BeTrue();
        folder.Relays.Select(r => r.RelayIdentityId).Should().Equal(a, b);

        var persisted = ReadLayout(settings, _personaId);
        persisted.Should().NotBeNull();
        persisted!.Slots.Should().ContainSingle();
        persisted.Slots[0].Kind.Should().Be(RelayRailSlotKind.Folder);
        persisted.Slots[0].FolderId.Should().Be(folderId.Value);
        persisted.Slots[0].MemberRelayIds.Should().Equal(a.Value, b.Value);
    }

    [Test]
    public async Task MoveRelayIntoFolderAsync_MovesRootRelayIntoFolder()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        var c = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"), (c, "C"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);
        var folderId = await service.GroupRelaysIntoFolderAsync(_personaId, a, b, "Ops");

        await service.MoveRelayIntoFolderAsync(_personaId, c, folderId);

        var rail = service.RailItems.ToList();
        rail.Should().ContainSingle();
        var folder = rail[0].Should().BeOfType<RelayFolderModel>().Which;
        folder.Relays.Select(r => r.RelayIdentityId).Should().Equal(a, b, c);
    }

    [Test]
    public async Task MoveRelayIntoFolderAsync_DissolvesEmptiedSourceFolder()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        var c = PublicIdentityId.New();
        var d = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"), (c, "C"), (d, "D"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);
        var f1 = await service.GroupRelaysIntoFolderAsync(_personaId, a, b, "One");
        var f2 = await service.GroupRelaysIntoFolderAsync(_personaId, c, d, "Two");

        await service.MoveRelayIntoFolderAsync(_personaId, a, f2);
        await service.MoveRelayIntoFolderAsync(_personaId, b, f2);

        var rail = service.RailItems.ToList();
        rail.Should().ContainSingle();
        var folder = rail[0].Should().BeOfType<RelayFolderModel>().Which;
        folder.FolderId.Should().Be(f2);
        folder.Relays.Select(r => r.RelayIdentityId).Should().Equal(c, d, a, b);
    }

    [Test]
    public async Task ExtractRelayFromFolderAsync_ReinsertsMemberAtRootIndex()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        var c = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"), (c, "C"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);
        await service.GroupRelaysIntoFolderAsync(_personaId, a, b, "Ops");
        // rail = [folder{a,b}, c]

        await service.ExtractRelayFromFolderAsync(_personaId, a, 1);

        var rail = service.RailItems.ToList();
        rail.Should().HaveCount(3);
        rail[0].Should().BeOfType<RelayFolderModel>();
        rail[1].Should().BeOfType<RelayChannelModel>().Which.RelayIdentityId.Should().Be(a);
        rail[2].Should().BeOfType<RelayChannelModel>().Which.RelayIdentityId.Should().Be(c);
    }

    [Test]
    public async Task ExtractRelayFromFolderAsync_DissolvesFolderWhenLastMemberLeaves()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);
        await service.GroupRelaysIntoFolderAsync(_personaId, a, b, "Ops");
        await service.ExtractRelayFromFolderAsync(_personaId, a, 0);
        // folder now holds only b
        await service.ExtractRelayFromFolderAsync(_personaId, b, 1);

        var rail = service.RailItems.ToList();
        rail.Should().HaveCount(2);
        rail.Should().AllBeOfType<RelayChannelModel>();
        rail.Cast<RelayChannelModel>().Select(r => r.RelayIdentityId).Should().Equal(a, b);
    }

    [Test]
    public async Task UngroupFolderAsync_SplicesMembersBackIntoRootOrder()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        var c = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"), (c, "C"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);
        var folderId = await service.GroupRelaysIntoFolderAsync(_personaId, a, b, "Ops");
        // rail = [folder{a,b}, c]

        await service.UngroupFolderAsync(_personaId, folderId);

        var rail = service.RailItems.ToList();
        rail.Should().HaveCount(3);
        rail.Should().AllBeOfType<RelayChannelModel>();
        rail.Cast<RelayChannelModel>().Select(r => r.RelayIdentityId).Should().Equal(a, b, c);
        var persisted = ReadLayout(settings, _personaId);
        persisted!.Slots.Should().OnlyContain(s => s.Kind == RelayRailSlotKind.Relay);
    }

    [Test]
    public async Task RenameFolderAsync_PersistsNewName()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);
        var folderId = await service.GroupRelaysIntoFolderAsync(_personaId, a, b, "Old Name");

        await service.RenameFolderAsync(_personaId, folderId, "New Name");

        var folder = service.RailItems.OfType<RelayFolderModel>().Single();
        folder.Name.Should().Be("New Name");
        var persisted = ReadLayout(settings, _personaId);
        persisted!.Slots[0].FolderName.Should().Be("New Name");
    }

    [Test]
    public async Task ReorderRailSlotsAsync_ReordersRootSlotsAndPersists()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        var c = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"), (c, "C"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);

        await service.ReorderRailSlotsAsync(_personaId, 0, 2);

        var rail = service.RailItems.Cast<RelayChannelModel>().ToList();
        rail.Select(r => r.RelayIdentityId).Should().Equal(b, c, a);
        var persisted = ReadLayout(settings, _personaId);
        persisted!.Slots.Select(s => s.RelayId).Should().Equal(b.Value, c.Value, a.Value);
    }

    [Test]
    public async Task SetFolderExpandedAsync_PersistsCollapsedState()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);
        var folderId = await service.GroupRelaysIntoFolderAsync(_personaId, a, b, "Ops");

        await service.SetFolderExpandedAsync(_personaId, folderId, false);

        var folder = service.RailItems.OfType<RelayFolderModel>().Single();
        folder.IsExpanded.Should().BeFalse();
        var persisted = ReadLayout(settings, _personaId);
        persisted!.Slots[0].IsExpanded.Should().BeFalse();
    }

    [Test]
    public async Task FolderUnreadCount_AggregatesMemberRelays()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);
        await service.GroupRelaysIntoFolderAsync(_personaId, a, b, "Ops");

        service.SetRelayUnreadCounts(new Dictionary<PublicIdentityId, int> { [a] = 3, [b] = 2 });

        var folder = service.RailItems.OfType<RelayFolderModel>().Single();
        folder.UnreadCount.Should().Be(5);
        folder.HasUnread.Should().BeTrue();
        service.TotalRelayUnreadCount.CurrentValue.Should().Be(5);
    }

    [Test]
    public async Task RemoveRelayAsync_RemovesFolderMemberAndPersists()
    {
        var settings = new RecordingSettingsRepository();
        var a = PublicIdentityId.New();
        var b = PublicIdentityId.New();
        SeedLinks((a, "A"), (b, "B"));

        using var service = CreateService(settings);
        await service.LoadRelaysForPersonaAsync(_personaId);
        await service.GroupRelaysIntoFolderAsync(_personaId, a, b, "Ops");

        await service.RemoveRelayAsync(_personaId, a);

        var rail = service.RailItems.ToList();
        rail.Should().ContainSingle();
        var folder = rail[0].Should().BeOfType<RelayFolderModel>().Which;
        folder.Relays.Select(r => r.RelayIdentityId).Should().Equal(b);
        var persisted = ReadLayout(settings, _personaId);
        persisted!.Slots[0].MemberRelayIds.Should().Equal(b.Value);
    }

    [Test]
    public async Task RelayConnectionStatusChangedEvent_UpdatesLiveStatusAndLatency()
    {
        var bus = new Percolator.Infrastructure.Events.InMemoryEventBus(
            NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance);
        var relayId = PublicIdentityId.New();
        SeedLinks((relayId, "Relay"));
        using var service = CreateService(eventSubscriber: bus);
        await service.LoadRelaysForPersonaAsync(_personaId);
        service.Relays.First(r => r.RelayIdentityId == relayId).Status
            .Should().Be(RelayConnectionStatus.Connected, "persisted binding state seeds the dot");

        var item = service.Relays.First(r => r.RelayIdentityId == relayId);

        await bus.PublishAsync(new Percolator.Application.Delivery.Events.RelayConnectionStatusChangedEvent(
            relayId, _personaId, Percolator.Application.Delivery.Events.MailboxConnectionStatus.Failed, 0));

        // The subscription marshals via ObserveOnCurrentSynchronizationContext — await the
        // condition rather than assuming inline delivery on a context-less test thread.
        SpinWait.SpinUntil(
                () => item.Status == RelayConnectionStatus.Failed, TimeSpan.FromSeconds(5))
            .Should().BeTrue("drain telemetry must overwrite the persisted binding seed");

        await bus.PublishAsync(new Percolator.Application.Delivery.Events.RelayConnectionStatusChangedEvent(
            relayId, _personaId, Percolator.Application.Delivery.Events.MailboxConnectionStatus.Connected, 37));

        SpinWait.SpinUntil(
                () => item.Status == RelayConnectionStatus.Connected && item.LatencyMs == 37,
                TimeSpan.FromSeconds(5))
            .Should().BeTrue("a recovered stream must restore Connected with measured latency");
    }

    [Test]
    public async Task RelayConnectionStatusChangedEvent_FromOtherPersona_IsIgnored()
    {
        var bus = new Percolator.Infrastructure.Events.InMemoryEventBus(
            NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance);
        var relayId = PublicIdentityId.New();
        SeedLinks((relayId, "Relay"));
        using var service = CreateService(eventSubscriber: bus);
        await service.LoadRelaysForPersonaAsync(_personaId);
        var before = service.Relays.First(r => r.RelayIdentityId == relayId).Status;

        await bus.PublishAsync(new Percolator.Application.Delivery.Events.RelayConnectionStatusChangedEvent(
            relayId, PublicIdentityId.New(), Percolator.Application.Delivery.Events.MailboxConnectionStatus.Failed, 0));

        var item = service.Relays.First(r => r.RelayIdentityId == relayId);

        // Give the marshalled delivery a window to run before asserting it was filtered.
        SpinWait.SpinUntil(
                () => item.Status != before, TimeSpan.FromMilliseconds(250))
            .Should().BeFalse(
                "a second persona's disconnect on the same relay must not overwrite the active persona's dot");
    }

    [Test]
    public async Task PersonaRelayUnlinkedEvent_FromActivePersona_DropsTileFromRail()
    {
        var bus = new Percolator.Infrastructure.Events.InMemoryEventBus(
            NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance);
        var kept = PublicIdentityId.New();
        var removed = PublicIdentityId.New();
        SeedLinks((kept, "Kept"), (removed, "Removed"));
        using var service = CreateService(eventSubscriber: bus);
        await service.LoadRelaysForPersonaAsync(_personaId);
        service.Relays.Should().HaveCount(2);

        // The exchange is gone from the query side before the event lands — reload must reflect it.
        SeedLinks((kept, "Kept"));
        await bus.PublishAsync(new Percolator.Application.Connections.Events.PersonaRelayUnlinkedEvent(
            _personaId, removed, Array.Empty<Percolator.Domain.Channels.ValueObjects.ChannelId>(), DateTimeOffset.UtcNow));

        SpinWait.SpinUntil(
                () => service.Relays.Count == 1, TimeSpan.FromSeconds(5))
            .Should().BeTrue(
                "deleting an exchange must remove its tile from the left rail immediately");
        service.Relays.Should().ContainSingle(r => r.RelayIdentityId == kept);
    }

    [Test]
    public async Task PersonaRelayUnlinkedEvent_FromOtherPersona_IsIgnored()
    {
        var bus = new Percolator.Infrastructure.Events.InMemoryEventBus(
            NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance);
        var relayId = PublicIdentityId.New();
        SeedLinks((relayId, "Relay"));
        using var service = CreateService(eventSubscriber: bus);
        await service.LoadRelaysForPersonaAsync(_personaId);

        await bus.PublishAsync(new Percolator.Application.Connections.Events.PersonaRelayUnlinkedEvent(
            PublicIdentityId.New(), relayId, Array.Empty<Percolator.Domain.Channels.ValueObjects.ChannelId>(), DateTimeOffset.UtcNow));

        // Give the marshalled delivery a window to run before asserting it was filtered.
        SpinWait.SpinUntil(
                () => service.Relays.Count != 1, TimeSpan.FromMilliseconds(250))
            .Should().BeFalse(
                "a second persona's unlink must not churn the active persona's rail");
    }
}
