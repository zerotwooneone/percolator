// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Microsoft.Extensions.DependencyInjection;
using Moq;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Startup.Services;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Security.Ports;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Desktop.Tests.Common;

/// <summary>
/// CTX-03 facade unit tests: the directories ctor-inject their session ports, so tests
/// supply mocked dependencies directly — no <c>Mock&lt;IAuthenticatedSession&gt;</c>
/// or scope plumbing.
/// </summary>
[TestFixture]
public sealed class DirectoryServiceTests
{
    private static IdentityProfile Profile(
        string name,
        IdentityRole role = IdentityRole.UserPersona,
        PublicIdentityId? id = null) =>
        IdentityProfile.Rehydrate(
            id ?? new PublicIdentityId(Guid.NewGuid()),
            name,
            role,
            IdentityState.Active,
            DateTimeOffset.UtcNow.AddDays(-1),
            disabledAtUtc: null,
            profileRevision: 1);

    // ---- PersonaDirectoryService ----

    private static PersonaDirectoryService PersonaService(
        out Mock<IIdentityProfileRepository> profiles,
        out Mock<Percolator.Application.Identities.IPersonaDeletionWorkflow> deletionWorkflow,
        out Mock<IDesktopSettingsRepository> settings,
        out Mock<Percolator.Apps.Chat.Features.Profiles.IProfileSyncWorkflow> profileSync)
    {
        profiles = new Mock<IIdentityProfileRepository>(MockBehavior.Strict);
        deletionWorkflow = new Mock<Percolator.Application.Identities.IPersonaDeletionWorkflow>(MockBehavior.Strict);
        settings = new Mock<IDesktopSettingsRepository>(MockBehavior.Strict);
        var provisioning = new Mock<Percolator.Application.Identities.IPersonaProvisioningService>(MockBehavior.Strict);
        profileSync = new Mock<Percolator.Apps.Chat.Features.Profiles.IProfileSyncWorkflow>(MockBehavior.Strict);
        var provider = new Mock<IServiceProvider>(MockBehavior.Strict);
        provider
            .Setup(p => p.GetService(typeof(Percolator.Application.Identities.IPersonaProvisioningService)))
            .Returns(provisioning.Object);
        provider
            .Setup(p => p.GetService(typeof(Percolator.Apps.Chat.Features.Profiles.IProfileSyncWorkflow)))
            .Returns(profileSync.Object);
        var scope = new Mock<Microsoft.Extensions.DependencyInjection.IServiceScope>(MockBehavior.Strict);
        scope.SetupGet(s => s.ServiceProvider).Returns(provider.Object);
        scope.Setup(s => s.Dispose());
        var scopeFactory = new Mock<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(MockBehavior.Strict);
        scopeFactory
            .Setup(f => f.CreateScope())
            .Returns(scope.Object);
        return new PersonaDirectoryService(
            profiles.Object, settings.Object, scopeFactory.Object, deletionWorkflow.Object);
    }

    [Test]
    public async Task PersonaList_FiltersToUserPersonas_MergesSettings_AndOrders()
    {
        var svc = PersonaService(
            out var profiles, out _, out var settings, out _);
        var aliceId = new PublicIdentityId(Guid.NewGuid());
        var bobId = new PublicIdentityId(Guid.NewGuid());
        profiles
            .Setup(p => p.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<IdentityProfile>
            {
                Profile("relay", IdentityRole.RelayHost),
                Profile("Alice", id: aliceId),
                Profile("Bob", id: bobId)
            });
        settings
            .Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<(PublicIdentityId, IdentityLaunchSettings)>
            {
                (bobId, new IdentityLaunchSettings(5152, 5153, true, 0))
            });

        var entries = await svc.ListAsync();

        entries.Should().HaveCount(2, "relay-host profiles are never exposed as personas");
        entries[0].DisplayName.Should().Be("Bob", "sidebar order wins before display name");
        entries[0].AutoStart.Should().BeTrue();
        entries[1].DisplayName.Should().Be("Alice");
        entries[1].AutoStart.Should().BeFalse();
    }

    [Test]
    public async Task PersonaUpdateProfile_DelegatesToProfileSyncWorkflow_WithProfileFields()
    {
        var svc = PersonaService(
            out _, out _, out _, out var profileSync);
        var personaId = new PublicIdentityId(Guid.NewGuid());
        var avatar = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
        PublishOwnProfileCommand? captured = null;
        profileSync
            .Setup(w => w.PublishOwnProfileAsync(It.IsAny<PublishOwnProfileCommand>(), It.IsAny<CancellationToken>()))
            .Callback<PublishOwnProfileCommand, CancellationToken>((c, _) => captured = c)
            .ReturnsAsync(DomainResult<uint>.Success(2));

        await svc.UpdateProfileAsync(personaId, "  New Name  ", "bio text", avatar);

        captured.Should().NotBeNull();
        captured!.OwnerId.Should().Be(personaId);
        captured.DisplayName.Should().Be("New Name", "the update trims surrounding whitespace");
        captured.UpdateStatusBio.Should().BeTrue();
        captured.StatusBio!.Value.Should().Be("bio text");
        captured.UpdateAvatar.Should().BeTrue();
        captured.Avatar!.ToArray().Should().Equal(avatar);
        captured.AdvanceRevision.Should().BeTrue();
    }

    [Test]
    public async Task PersonaUpdateProfile_WhenPublishFails_Throws()
    {
        var svc = PersonaService(
            out _, out _, out _, out var profileSync);
        profileSync
            .Setup(w => w.PublishOwnProfileAsync(It.IsAny<PublishOwnProfileCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<uint>.Failure(new DomainError("MISSING_PROFILE", "persona profile not found")));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.UpdateProfileAsync(new PublicIdentityId(Guid.NewGuid()), "New", null, null));
    }

    [Test]
    public async Task PersonaShredAndDelete_DelegatesToPersonaDeletionWorkflow()
    {
        var svc = PersonaService(
            out _, out var deletionWorkflow, out _, out _);
        var id = new PublicIdentityId(Guid.NewGuid());
        deletionWorkflow
            .Setup(w => w.DeletePersonaAsync(id, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        await svc.ShredAndDeleteAsync(id);

        deletionWorkflow.Verify(
            w => w.DeletePersonaAsync(id, true, It.IsAny<CancellationToken>()),
            Times.Once,
            "the atomic teardown workflow owns key/profile/settings shred plus every persona-scoped table");
    }

    [Test]
    public async Task PersonaShredAndDelete_WhenWorkflowFails_Throws()
    {
        var svc = PersonaService(
            out _, out var deletionWorkflow, out _, out _);
        var id = new PublicIdentityId(Guid.NewGuid());
        deletionWorkflow
            .Setup(w => w.DeletePersonaAsync(id, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Failure(new DomainError("PERSONA_DELETE_FAILED", "tx aborted")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.ShredAndDeleteAsync(id));
    }

    // ---- ExchangeDirectoryService ----

    private static ExchangeDirectoryService ExchangeService(
        out Mock<IRelayDirectory> directory,
        out Mock<IIdentityProfileRepository> profiles,
        out Mock<IRelayMailboxCapabilityStore> capabilities,
        out Mock<IPeerTransportServer> transport,
        out Mock<IDesktopSettingsRepository> settings,
        out SelfHostedRelayIdentityContext selfHosted,
        out Mock<IRelayDeletionWorkflow> deletion,
        out Mock<IExchangeLaunchSelectionStore> selectionStore)
    {
        directory = new Mock<IRelayDirectory>(MockBehavior.Strict);
        profiles = new Mock<IIdentityProfileRepository>(MockBehavior.Strict);
        capabilities = new Mock<IRelayMailboxCapabilityStore>(MockBehavior.Strict);
        transport = new Mock<IPeerTransportServer>(MockBehavior.Strict);
        settings = new Mock<IDesktopSettingsRepository>(MockBehavior.Strict);
        selfHosted = new SelfHostedRelayIdentityContext();
        deletion = new Mock<IRelayDeletionWorkflow>(MockBehavior.Strict);
        selectionStore = new Mock<IExchangeLaunchSelectionStore>(MockBehavior.Strict);
        return new ExchangeDirectoryService(
            directory.Object, profiles.Object, capabilities.Object, transport.Object, settings.Object,
            new Mock<IPreKeyMaintenanceService>(MockBehavior.Loose).Object,
            new Mock<IServiceScopeFactory>(MockBehavior.Loose).Object,
            selfHosted, deletion.Object, selectionStore.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ExchangeDirectoryService>.Instance);
    }

    [Test]
    public async Task ExchangeList_MergesSavedPortPreferences()
    {
        var svc = ExchangeService(
            out var directory, out _, out _, out _, out var settings, out _, out _, out _);
        var relayId = new PublicIdentityId(Guid.NewGuid());
        var linked = new PublicIdentityId(Guid.NewGuid());
        directory
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RelayDirectoryEntry>
            {
                new(relayId, "Hub", RelayEndpoint.FromHostAndPort("127.0.0.1", 5152), true,
                    new List<PublicIdentityId> { linked })
            });
        settings
            .Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<(PublicIdentityId, IdentityLaunchSettings)>
            {
                (relayId, new IdentityLaunchSettings(5300, null, false, 2))
            });

        var entries = await svc.ListAsync();

        entries.Should().ContainSingle();
        entries[0].RelayIdentityId.Should().Be(relayId.Value);
        entries[0].PreferredPort.Should().Be(5300, "the settings row overrides the endpoint port");
        entries[0].IsSelfHosted.Should().BeTrue();
        entries[0].LinkedPersonaIds.Should().Equal(linked.Value);
    }

    [Test]
    public async Task ExchangeLink_ForwardsDirectoryResult()
    {
        var svc = ExchangeService(
            out var directory, out _, out _, out _, out _, out _, out _, out _);
        var relayId = new PublicIdentityId(Guid.NewGuid());
        var personaId = new PublicIdentityId(Guid.NewGuid());
        directory
            .Setup(d => d.LinkIdentityAsync(
                relayId,
                personaId,
                It.IsAny<Percolator.Domain.Identities.ValueObjects.DeviceId>(),
                It.IsAny<DrainToken?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => DomainResult<RelayMailboxBinding>.Success(new RelayMailboxBinding(
                personaId,
                Percolator.Domain.Identities.ValueObjects.DeviceId.Primary,
                DrainToken.GenerateRandom(),
                Percolator.Domain.Identities.ValueObjects.RegistrationId.GenerateRandom(),
                DateTimeOffset.UtcNow)));

        var ok = await svc.LinkPersonaAsync(relayId, personaId);
        ok.IsSuccess.Should().BeTrue();

        directory
            .Setup(d => d.LinkIdentityAsync(
                relayId,
                personaId,
                It.IsAny<Percolator.Domain.Identities.ValueObjects.DeviceId>(),
                It.IsAny<DrainToken?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<RelayMailboxBinding>.Failure(
                new DomainError("ALREADY_LINKED", "already linked")));

        var failed = await svc.LinkPersonaAsync(relayId, personaId);
        failed.IsFailure.Should().BeTrue();
        failed.Error.Code.Should().Be("ALREADY_LINKED",
            "directory failures must surface to the gate, not be swallowed");
    }

    [Test]
    public async Task ExchangeUnlink_WithoutPurge_NeverTouchesCapabilityStore()
    {
        var svc = ExchangeService(
            out var directory, out _, out var capabilities, out _, out _, out _, out _, out _);
        var relayId = new PublicIdentityId(Guid.NewGuid());
        var personaId = new PublicIdentityId(Guid.NewGuid());
        directory
            .Setup(d => d.UnlinkIdentityAsync(relayId, personaId, It.IsAny<Percolator.Domain.Identities.ValueObjects.DeviceId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        var result = await svc.UnlinkPersonaAsync(relayId, personaId, purgeQueuedEnvelopes: false);

        result.IsSuccess.Should().BeTrue();
        capabilities.Verify(
            c => c.PurgeMailboxAsync(It.IsAny<RelayDeviceAccountId>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "a non-purge unlink is a pure binding row delete");
        directory.Verify(
            d => d.GetMailboxTokensAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<Percolator.Domain.Identities.ValueObjects.DeviceId>(), It.IsAny<PublicIdentityId>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task ExchangeStart_WhenTransportAlreadyRunning_ReturnsBoundPort()
    {
        var svc = ExchangeService(
            out _, out _, out _, out var transport, out _, out _, out _, out _);
        transport.SetupGet(t => t.IsRunning).Returns(true);
        transport.SetupGet(t => t.BoundPort).Returns(new PortNumber(5400));

        var descriptor = new ExchangeLaunchDescriptor(
            Guid.NewGuid(), "Hub", 5152, new Mock<IPortLease>().Object);
        var bound = await svc.StartSelfHostedEndpointAsync(descriptor);

        bound.Should().Be(5400,
            "a second self-hosted exchange shares the already-bound listener");
        transport.Verify(
            t => t.StartAsync(
                It.IsAny<System.Net.IPAddress>(),
                It.IsAny<PortNumber>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task ExchangeStart_ConvergesStoredEndpointToBoundPort()
    {
        var svc = ExchangeService(
            out var directory, out _, out _, out var transport, out _, out _, out _, out _);
        var relayId = Guid.NewGuid();
        transport.SetupGet(t => t.IsRunning).Returns(false);
        transport
            .Setup(t => t.StartAsync(
                It.IsAny<System.Net.IPAddress>(),
                It.IsAny<PortNumber>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        transport.SetupGet(t => t.BoundPort).Returns(new PortNumber(5101));
        directory
            .Setup(d => d.UpdateLocalRelayHostEndpointAsync(
                It.IsAny<PublicIdentityId>(),
                It.IsAny<RelayEndpoint>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());
        var lease = new Mock<IPortLease>();
        var descriptor = new ExchangeLaunchDescriptor(relayId, "Hub", 5100, lease.Object);

        var bound = await svc.StartSelfHostedEndpointAsync(descriptor);

        bound.Should().Be(5101);
        lease.Verify(l => l.Dispose(), Times.Once,
            "the port-claim socket must be released before the transport binds");
        directory.Verify(
            d => d.UpdateLocalRelayHostEndpointAsync(
                new PublicIdentityId(relayId),
                It.Is<RelayEndpoint>(e => e.Port == 5101),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "the lease can land off the preferred port; personas must dial the bound port");
    }

    [Test]
    public async Task ExchangeDelete_OwnedListener_StopsTransport_UnlinksAndShreds()
    {
        var svc = ExchangeService(
            out var directory, out _, out _, out var transport, out _, out var selfHosted,
            out var deletion, out var selectionStore);
        var relayId = new PublicIdentityId(Guid.NewGuid());
        var persona = new PublicIdentityId(Guid.NewGuid());
        var otherSelected = Guid.NewGuid();
        selfHosted.SetRelayIdentity(relayId);
        directory
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RelayDirectoryEntry>
            {
                new(relayId, "Hub", RelayEndpoint.FromHostAndPort("127.0.0.1", 5100), true,
                    new List<PublicIdentityId> { persona })
            });
        transport
            .Setup(t => t.StopAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        deletion
            .Setup(d => d.UnlinkPersonaFromRelayAsync(
                persona, relayId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());
        deletion
            .Setup(d => d.DeleteExchangeRegistrationAsync(relayId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());
        selectionStore
            .Setup(s => s.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid> { relayId.Value, otherSelected });
        selectionStore
            .Setup(s => s.SaveAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await svc.DeleteSelfHostedAsync(relayId);

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        transport.Verify(t => t.StopAsync(It.IsAny<CancellationToken>()), Times.Once);
        selfHosted.RelayIdentityId.Should().BeNull("the identity context clears with its listener");
        deletion.Verify(
            d => d.UnlinkPersonaFromRelayAsync(persona, relayId, false, It.IsAny<CancellationToken>()),
            Times.Once,
            "the registration shred replaces the per-mailbox purge");
        deletion.Verify(
            d => d.DeleteExchangeRegistrationAsync(relayId, It.IsAny<CancellationToken>()),
            Times.Once);
        selectionStore.Verify(
            s => s.SaveAsync(
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(otherSelected)),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "the deleted exchange must leave the persisted launch selection");
    }

    [Test]
    public async Task ExchangeDelete_OtherExchangeOwnsListener_LeavesTransportRunning()
    {
        var svc = ExchangeService(
            out var directory, out _, out _, out var transport, out _, out var selfHosted,
            out var deletion, out var selectionStore);
        var relayId = new PublicIdentityId(Guid.NewGuid());
        var running = new PublicIdentityId(Guid.NewGuid());
        selfHosted.SetRelayIdentity(running);
        directory
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RelayDirectoryEntry>
            {
                new(relayId, "Hub", RelayEndpoint.FromHostAndPort("127.0.0.1", 5100), true,
                    new List<PublicIdentityId>())
            });
        deletion
            .Setup(d => d.DeleteExchangeRegistrationAsync(relayId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());
        selectionStore
            .Setup(s => s.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Guid>());
        selectionStore
            .Setup(s => s.SaveAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var result = await svc.DeleteSelfHostedAsync(relayId);

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        transport.Verify(
            t => t.StopAsync(It.IsAny<CancellationToken>()),
            Times.Never,
            "deleting a stopped exchange must not kill a different exchange's listener");
        selfHosted.RelayIdentityId.Should().Be(running);
    }

    [Test]
    public async Task ExchangeDelete_RemoteRegistration_FailsNotSelfHosted()
    {
        var svc = ExchangeService(
            out var directory, out _, out _, out _, out _, out _, out _, out _);
        var relayId = new PublicIdentityId(Guid.NewGuid());
        directory
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RelayDirectoryEntry>
            {
                new(relayId, "percolator://remote.example.com:5102",
                    RelayEndpoint.FromHostAndPort("remote.example.com", 5102), false,
                    new List<PublicIdentityId>())
            });

        var result = await svc.DeleteSelfHostedAsync(relayId);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("RELAY_NOT_SELF_HOSTED");
    }
}
