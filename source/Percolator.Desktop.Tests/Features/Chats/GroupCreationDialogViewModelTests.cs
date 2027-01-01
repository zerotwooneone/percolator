// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;

[TestFixture]
public sealed class GroupCreationDialogViewModelTests
{
    private PublicIdentityId _activePersonaId;
    private Mock<IDialogContext<GroupCreationDialogParameter, GroupCreationDialogResult>> _dialogContextMock = null!;
    private Mock<IPeerContactQueryService> _contactQueryMock = null!;
    private Mock<IPersonaRelayQueryService> _relayQueryMock = null!;
    private Mock<IConversationListQueryService> _conversationQueryMock = null!;
    private Mock<IGroupLifecycleService> _groupLifecycleMock = null!;
    private Mock<Percolator.Desktop.Common.Services.IFilePickerService> _filePickerMock = null!;
    private FakeConversationStateService _conversationStateService = null!;

    private RelayEndpoint _relayEndpoint;
    private PublicIdentityId _relayId;
    private PublicIdentityId _contactId;

    [SetUp]
    public void SetUp()
    {
        _activePersonaId = PublicIdentityId.New();
        _relayId = PublicIdentityId.New();
        _contactId = PublicIdentityId.New();
        _relayEndpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", 5100);

        _dialogContextMock = new Mock<IDialogContext<GroupCreationDialogParameter, GroupCreationDialogResult>>();
        _dialogContextMock.Setup(d => d.Data).Returns(new GroupCreationDialogParameter(_activePersonaId, _relayId));

        _contactQueryMock = new Mock<IPeerContactQueryService>();
        _contactQueryMock.Setup(c => c.GetContactSummariesAsync(_activePersonaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PeerContactSummaryReadModel>
            {
                new PeerContactSummaryReadModel(_contactId, "Bob", PeerTrustLevel.Verified, ContactState.Active, DateTimeOffset.UtcNow, true)
            });

        _relayQueryMock = new Mock<IPersonaRelayQueryService>();
        _relayQueryMock.Setup(r => r.GetRelayLinksForPersonaAsync(_activePersonaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaRelayLinkReadModel>
            {
                new PersonaRelayLinkReadModel(_relayId, "Local Relay", _relayEndpoint, false, RelayBindingStatus.Active)
            });

        _conversationQueryMock = new Mock<IConversationListQueryService>();
        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_activePersonaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel>
            {
                new(ChannelId.New(), ConversationChannelKind.Direct, _contactId, "Bob", string.Empty,
                    0UL, 0, null, false, _relayEndpoint.Value, _relayId)
            });

        _groupLifecycleMock = new Mock<IGroupLifecycleService>();
        _filePickerMock = new Mock<Percolator.Desktop.Common.Services.IFilePickerService>();
        _groupLifecycleMock
            .Setup(g => g.CreateGroupAsync(It.IsAny<CreateGroupCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<ChannelId>.Success(ChannelId.New()));

        _conversationStateService = new FakeConversationStateService();
    }

    [TearDown]
    public void TearDown()
    {
        _conversationStateService.Dispose();
    }

    private GroupCreationDialogViewModel CreateViewModel()
    {
        return new GroupCreationDialogViewModel(
            _dialogContextMock.Object,
            _contactQueryMock.Object,
            _relayQueryMock.Object,
            _conversationQueryMock.Object,
            _conversationStateService,
            _groupLifecycleMock.Object,
            _filePickerMock.Object,
            new ImageDownscalerService(),
            TimeProvider.System,
            NullLogger<GroupCreationDialogViewModel>.Instance);
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var act1 = () => new GroupCreationDialogViewModel(
            null!,
            _contactQueryMock.Object,
            _relayQueryMock.Object,
            _conversationQueryMock.Object,
            _conversationStateService,
            _groupLifecycleMock.Object,
            _filePickerMock.Object,
            new ImageDownscalerService(),
            TimeProvider.System,
            NullLogger<GroupCreationDialogViewModel>.Instance);
        act1.Should().Throw<ArgumentNullException>().WithParameterName("dialogContext");

        var act2 = () => new GroupCreationDialogViewModel(
            _dialogContextMock.Object,
            null!,
            _relayQueryMock.Object,
            _conversationQueryMock.Object,
            _conversationStateService,
            _groupLifecycleMock.Object,
            _filePickerMock.Object,
            new ImageDownscalerService(),
            TimeProvider.System,
            NullLogger<GroupCreationDialogViewModel>.Instance);
        act2.Should().Throw<ArgumentNullException>().WithParameterName("contactQueryService");
    }

    [Test]
    public async Task LoadAsync_PopulatesRelaysAndContacts()
    {
        using var vm = CreateViewModel();
        await vm.LoadAsync(_dialogContextMock.Object.Data);

        vm.AvailableRelays.Should().HaveCount(1);
        vm.SelectedRelay.Should().NotBeNull();
        vm.SelectedRelay!.Endpoint.Should().Be(_relayEndpoint);

        vm.Contacts.Should().HaveCount(1);
        vm.Contacts[0].DisplayName.Should().Be("Bob");
    }

    [Test]
    public async Task LoadAsync_DefaultSelection_SkipsSelfHostedRelay()
    {
        var remoteRelayId = PublicIdentityId.New();
        var remoteEndpoint = RelayEndpoint.FromHostAndPort("relay.example.com", 5100);
        _dialogContextMock.Setup(d => d.Data)
            .Returns(new GroupCreationDialogParameter(_activePersonaId));
        _relayQueryMock
            .Setup(r => r.GetRelayLinksForPersonaAsync(_activePersonaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PersonaRelayLinkReadModel>
            {
                new PersonaRelayLinkReadModel(_relayId, "Local Relay", _relayEndpoint, true, RelayBindingStatus.Active),
                new PersonaRelayLinkReadModel(remoteRelayId, "Remote Relay", remoteEndpoint, false, RelayBindingStatus.Active)
            });

        using var vm = CreateViewModel();
        await vm.LoadAsync(_dialogContextMock.Object.Data);

        vm.SelectedRelay.Should().NotBeNull();
        vm.SelectedRelay!.RelayIdentityId.Should().Be(remoteRelayId,
            "the self-hosted exchange must never be the silent default");
    }

    [Test]
    public async Task LoadAsync_EnrichesContactRowsWithConversationDisplayNameAndAvatar()
    {
        var avatar = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        _conversationStateService.BackingList.Add(new ConversationSummaryModel(
            conversationId: ChannelId.New(),
            peerOrGroupId: _contactId,
            displayName: "Robert B.",
            kind: ConversationChannelKind.Direct,
            relayId: _relayId,
            lastMessageSnippet: string.Empty,
            lastActivityUtc: DateTimeOffset.UtcNow,
            avatarBytes: avatar));

        using var vm = CreateViewModel();
        await vm.LoadAsync(_dialogContextMock.Object.Data);

        var contact = vm.Contacts.Should().ContainSingle().Subject;
        contact.DisplayName.Should().Be("Robert B.",
            "the enriched conversation display name wins over the raw contact nickname");
        contact.AvatarBytes.Should().BeSameAs(avatar);
    }

    [Test]
    public async Task LoadAsync_DuplicatePeerRows_DoesNotThrowAndPrefersAvatar()
    {
        // Same peer can surface twice — e.g. a pending-outbound row alongside the
        // active conversation, or per-relay entries. Dedup must not throw.
        var avatar = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        _conversationStateService.BackingList.Add(new ConversationSummaryModel(
            conversationId: null,
            peerOrGroupId: _contactId,
            displayName: "Bob (pending)",
            kind: ConversationChannelKind.Direct,
            relayId: _relayId,
            lastMessageSnippet: string.Empty,
            lastActivityUtc: DateTimeOffset.UtcNow,
            isPendingOutbound: true,
            deliveryStatus: ConversationDeliveryStatus.Pending));
        _conversationStateService.BackingList.Add(new ConversationSummaryModel(
            conversationId: ChannelId.New(),
            peerOrGroupId: _contactId,
            displayName: "Bob",
            kind: ConversationChannelKind.Direct,
            relayId: _relayId,
            lastMessageSnippet: string.Empty,
            lastActivityUtc: DateTimeOffset.UtcNow,
            avatarBytes: avatar));

        using var vm = CreateViewModel();
        var act = () => vm.LoadAsync(_dialogContextMock.Object.Data);
        await act.Should().NotThrowAsync();

        var contact = vm.Contacts.Should().ContainSingle().Subject;
        contact.AvatarBytes.Should().BeSameAs(avatar, "the avatar-bearing row wins the dedup");
    }

    [Test]
    public async Task CanCreate_ValidatesRequiredFields()
    {
        using var vm = CreateViewModel();
        await vm.LoadAsync(_dialogContextMock.Object.Data);

        vm.CanCreate.Should().BeFalse(); // Name empty, contact not selected

        vm.GroupName = "Secret Project";
        vm.CanCreate.Should().BeFalse(); // Contact not yet selected

        vm.Contacts[0].IsSelected = true;
        vm.CanCreate.Should().BeTrue();
    }

    [Test]
    public async Task CreateGroupCommand_RegistersConversationAndClosesDialog()
    {
        using var vm = CreateViewModel();
        await vm.LoadAsync(_dialogContextMock.Object.Data);

        vm.GroupName = "Alpha Team";
        vm.Contacts[0].IsSelected = true;

        await vm.CreateGroupCommand.ExecuteAsync(null);

        _dialogContextMock.Verify(d => d.Close(It.Is<GroupCreationDialogResult>(r =>
            r.IsSuccess &&
            r.GroupName == "Alpha Team" &&
            r.RelayEndpoint == _relayEndpoint &&
            r.SelectedMemberIds != null &&
            r.SelectedMemberIds.Contains(_contactId))), Times.Once);
    }

    [Test]
    public async Task CreateGroupCommand_PassesDescriptionAndAvatarToLifecycleService()
    {
        using var vm = CreateViewModel();
        await vm.LoadAsync(_dialogContextMock.Object.Data);

        vm.GroupName = "Alpha Team";
        vm.GroupDescription = "weekly sync channel";
        vm.GroupAvatarPng = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        vm.Contacts[0].IsSelected = true;

        CreateGroupCommand? captured = null;
        _groupLifecycleMock
            .Setup(g => g.CreateGroupAsync(It.IsAny<CreateGroupCommand>(), It.IsAny<CancellationToken>()))
            .Callback<CreateGroupCommand, CancellationToken>((cmd, _) => captured = cmd)
            .ReturnsAsync(DomainResult<ChannelId>.Success(ChannelId.New()));

        await vm.CreateGroupCommand.ExecuteAsync(null);

        captured.Should().NotBeNull();
        captured!.Description.Should().Be("weekly sync channel");
        captured.Avatar.Should().NotBeNull();
        captured.Avatar!.MimeType.Should().Be("image/png");
    }

    [Test]
    public async Task CreateGroupCommand_OmitsDescriptionAndAvatarWhenUnset()
    {
        using var vm = CreateViewModel();
        await vm.LoadAsync(_dialogContextMock.Object.Data);

        vm.GroupName = "Alpha Team";
        vm.Contacts[0].IsSelected = true;

        CreateGroupCommand? captured = null;
        _groupLifecycleMock
            .Setup(g => g.CreateGroupAsync(It.IsAny<CreateGroupCommand>(), It.IsAny<CancellationToken>()))
            .Callback<CreateGroupCommand, CancellationToken>((cmd, _) => captured = cmd)
            .ReturnsAsync(DomainResult<ChannelId>.Success(ChannelId.New()));

        await vm.CreateGroupCommand.ExecuteAsync(null);

        captured.Should().NotBeNull();
        captured!.Description.Should().BeNull();
        captured.Avatar.Should().BeNull();
    }

    [Test]
    public void CancelCommand_ClosesDialogWithCancelledResult()
    {
        using var vm = CreateViewModel();

        vm.CancelCommand.Execute(null);

        _dialogContextMock.Verify(d => d.Close(It.Is<GroupCreationDialogResult>(r => !r.IsSuccess)), Times.Once);
    }
}
