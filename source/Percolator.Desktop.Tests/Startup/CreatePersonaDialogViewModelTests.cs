// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Moq;
using Percolator.Application.Delivery.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Startup.ViewModels;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;

namespace Percolator.Desktop.Tests.Startup;

[TestFixture]
public sealed class CreatePersonaDialogViewModelTests
{
    private Mock<IDialogContext<PersonaEditorInput, PersonaEditorResult?>> _dialogContext = null!;
    private readonly IIdenticonGenerator _identicons = new IdenticonGenerator();
    private Mock<IPersonaRelayQueryService> _relayQuery = null!;
    private Mock<IRelayDirectory> _relayDirectory = null!;
    private Mock<IDialogService> _dialogService = null!;
    private Mock<IFilePickerService> _filePicker = null!;

    [SetUp]
    public void SetUp()
    {
        _dialogContext = new Mock<IDialogContext<PersonaEditorInput, PersonaEditorResult?>>(MockBehavior.Strict);
        _relayQuery = new Mock<IPersonaRelayQueryService>(MockBehavior.Strict);
        _relayDirectory = new Mock<IRelayDirectory>(MockBehavior.Strict);
        _dialogService = new Mock<IDialogService>(MockBehavior.Strict);
        _filePicker = new Mock<IFilePickerService>(MockBehavior.Strict);

        _dialogContext.SetupGet(d => d.Data).Returns(PersonaEditorInput.ForCreate(5100));
        _dialogContext.SetupGet(d => d.WindowHandle)
            .Returns((global::Percolator.Desktop.Common.Windowing.IWindowHandle?)null);
    }


    [Test]
    public void InitializeForCreate_DefaultsToCreateStateAndCanRerollAvatar()
    {
        var vm = new CreatePersonaDialogViewModel(
            _dialogContext.Object,
            _identicons,
            _relayQuery.Object,
            _relayDirectory.Object,
            _dialogService.Object,
            _filePicker.Object,
            Mock.Of<IAvatarImageProcessor>());

        vm.Title.Should().Be("Create Persona");
        vm.PrimaryText.Should().Be("Create Persona");
        vm.CanRerollAvatar.Should().BeTrue();
        vm.HasConnectedRelays.Should().BeFalse();
        vm.ConnectedRelays.Should().BeEmpty();
    }

    [Test]
    public async Task InitializeForEdit_LoadsConnectedRelaysFromQueryService()
    {
        var personaId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();
        var endpoint = RelayEndpoint.FromHostAndPort("relay.example.com", 5102);

        var links = new List<PersonaRelayLinkReadModel>
        {
            new(relayId, "Primary Relay", endpoint, IsLocalRelayHost: false, RelayBindingStatus.Active)
        };

        _relayQuery
            .Setup(q => q.GetRelayLinksForPersonaAsync(personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(links);

        var input = PersonaEditorInput.ForEdit("Alice", 5100, personaId);
        _dialogContext.SetupGet(d => d.Data).Returns(input);

        var vm = new CreatePersonaDialogViewModel(
            _dialogContext.Object,
            _identicons,
            _relayQuery.Object,
            _relayDirectory.Object,
            _dialogService.Object,
            _filePicker.Object,
            Mock.Of<IAvatarImageProcessor>());

        // Await background relay load
        await vm.LoadRelaysAsync(personaId);

        vm.Title.Should().Be("Edit Profile");
        vm.PrimaryText.Should().Be("Save Changes");
        vm.CanRerollAvatar.Should().BeFalse();
        vm.HasConnectedRelays.Should().BeTrue();
        vm.ConnectedRelays.Should().HaveCount(1);
        vm.ConnectedRelays[0].DisplayName.Should().Be("Primary Relay");
        vm.ConnectedRelays[0].IsEnabled.Should().BeTrue();
    }

    [Test]
    public async Task Save_PersistsUpdatedRelayLinkStatus()
    {
        var personaId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();
        var endpoint = RelayEndpoint.FromHostAndPort("relay.example.com", 5102);

        var links = new List<PersonaRelayLinkReadModel>
        {
            new(relayId, "Primary Relay", endpoint, IsLocalRelayHost: false, RelayBindingStatus.Active)
        };

        _relayQuery
            .Setup(q => q.GetRelayLinksForPersonaAsync(personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(links);

        _relayDirectory
            .Setup(d => d.SetMailboxBindingStatusAsync(relayId, personaId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, RelayBindingStatus.Inactive, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        PersonaEditorResult? savedResult = null;
        _dialogContext
            .Setup(d => d.Close(It.IsAny<PersonaEditorResult>()))
            .Callback<PersonaEditorResult?>(r => savedResult = r);

        var input = PersonaEditorInput.ForEdit("Alice", 5100, personaId);
        _dialogContext.SetupGet(d => d.Data).Returns(input);

        var vm = new CreatePersonaDialogViewModel(
            _dialogContext.Object,
            _identicons,
            _relayQuery.Object,
            _relayDirectory.Object,
            _dialogService.Object,
            _filePicker.Object,
            Mock.Of<IAvatarImageProcessor>());

        await vm.LoadRelaysAsync(personaId);

        // User disables the relay
        vm.ConnectedRelays[0].IsEnabled = false;

        await vm.SaveCommand.ExecuteAsync(null);

        _relayDirectory.Verify(
            d => d.SetMailboxBindingStatusAsync(relayId, personaId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, RelayBindingStatus.Inactive, It.IsAny<CancellationToken>()),
            Times.Once);

        savedResult.Should().NotBeNull();
        savedResult!.DisplayName.Should().Be("Alice");
    }

    [Test]
    public async Task Save_WhenEnablingRelayWhileLinkedElsewhere_PromptsCrossRelayWarning()
    {
        var personaId = PublicIdentityId.New();
        var linkedRelayId = PublicIdentityId.New();
        var enablingRelayId = PublicIdentityId.New();
        var endpoint = RelayEndpoint.FromHostAndPort("relay.example.com", 5102);

        var links = new List<PersonaRelayLinkReadModel>
        {
            new(enablingRelayId, "New Relay", endpoint, IsLocalRelayHost: false, RelayBindingStatus.Inactive)
        };

        _relayQuery
            .Setup(q => q.GetRelayLinksForPersonaAsync(personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(links);

        // Persona is already linked to a different relay in the directory.
        _relayDirectory
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RelayDirectoryEntry>
            {
                new(linkedRelayId, "Existing Relay", RelayEndpoint.FromHostAndPort("other.example.com", 5103), false,
                    new List<PublicIdentityId> { personaId })
            });

        _relayDirectory
            .Setup(d => d.SetMailboxBindingStatusAsync(enablingRelayId, personaId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, RelayBindingStatus.Active, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        DialogRequest? capturedRequest = null;
        _dialogService
            .Setup(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()))
            .Callback<DialogRequest, CancellationToken, global::Percolator.Desktop.Common.Windowing.IWindowHandle?>((r, _, _) => capturedRequest = r)
            .ReturnsAsync(DialogResult.Primary);

        PersonaEditorResult? savedResult = null;
        _dialogContext
            .Setup(d => d.Close(It.IsAny<PersonaEditorResult>()))
            .Callback<PersonaEditorResult?>(r => savedResult = r);

        var input = PersonaEditorInput.ForEdit("Alice", 5100, personaId);
        _dialogContext.SetupGet(d => d.Data).Returns(input);

        var vm = new CreatePersonaDialogViewModel(
            _dialogContext.Object,
            _identicons,
            _relayQuery.Object,
            _relayDirectory.Object,
            _dialogService.Object,
            _filePicker.Object,
            Mock.Of<IAvatarImageProcessor>());

        await vm.LoadRelaysAsync(personaId);

        // User enables the previously-inactive relay.
        vm.ConnectedRelays[0].IsEnabled = true;

        await vm.SaveCommand.ExecuteAsync(null);

        capturedRequest.Should().NotBeNull("HAZ-CROSS-RELAY-IDENTITY-CORRELATION requires a confirmation prompt");
        capturedRequest!.Title.Should().Be("Cross-Relay Identity Correlation");
        _relayDirectory.Verify(
            d => d.SetMailboxBindingStatusAsync(enablingRelayId, personaId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, RelayBindingStatus.Active, It.IsAny<CancellationToken>()),
            Times.Once);
        savedResult.Should().NotBeNull();
    }

    [Test]
    public async Task Save_WhenCrossRelayWarningDeclined_DoesNotPersistOrClose()
    {
        var personaId = PublicIdentityId.New();
        var linkedRelayId = PublicIdentityId.New();
        var enablingRelayId = PublicIdentityId.New();
        var endpoint = RelayEndpoint.FromHostAndPort("relay.example.com", 5102);

        var links = new List<PersonaRelayLinkReadModel>
        {
            new(enablingRelayId, "New Relay", endpoint, IsLocalRelayHost: false, RelayBindingStatus.Inactive)
        };

        _relayQuery
            .Setup(q => q.GetRelayLinksForPersonaAsync(personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(links);

        _relayDirectory
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RelayDirectoryEntry>
            {
                new(linkedRelayId, "Existing Relay", RelayEndpoint.FromHostAndPort("other.example.com", 5103), false,
                    new List<PublicIdentityId> { personaId })
            });

        _dialogService
            .Setup(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DialogResult.None);

        var input = PersonaEditorInput.ForEdit("Alice", 5100, personaId);
        _dialogContext.SetupGet(d => d.Data).Returns(input);

        var vm = new CreatePersonaDialogViewModel(
            _dialogContext.Object,
            _identicons,
            _relayQuery.Object,
            _relayDirectory.Object,
            _dialogService.Object,
            _filePicker.Object,
            Mock.Of<IAvatarImageProcessor>());

        await vm.LoadRelaysAsync(personaId);
        vm.ConnectedRelays[0].IsEnabled = true;

        await vm.SaveCommand.ExecuteAsync(null);

        _relayDirectory.Verify(
            d => d.SetMailboxBindingStatusAsync(It.IsAny<PublicIdentityId>(), It.IsAny<PublicIdentityId>(), It.IsAny<Percolator.Domain.Identities.ValueObjects.DeviceId>(), It.IsAny<RelayBindingStatus>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _dialogContext.Verify(d => d.Close(It.IsAny<PersonaEditorResult?>()), Times.Never);
    }
}
