// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using IOutboundConnectionWorkflow = Percolator.Application.Connections.IOutboundConnectionWorkflow;
using OutboundConnectionResult = Percolator.Application.Connections.OutboundConnectionResult;
using AppOutboundStatus = Percolator.Application.Connections.OutboundConnectionStatus;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Invitations;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Desktop.Tests.Features.Chats;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Desktop.Tests.Features.Transports;

[TestFixture]
public sealed class AddConnectionDialogViewModelTests
{
    private Mock<IPeerInvitationCodec> _mockCodec = null!;
    private Mock<IOutboundConnectionWorkflow> _mockOutboundWorkflow = null!;
    private Mock<IRelayDirectory> _mockRelayDirectory = null!;
    private Mock<IRelayLinkWorkflow> _mockRelayLinkWorkflow = null!;
    private Mock<IRelayEndpointScanWorkflow> _mockScanWorkflow = null!;
    private Mock<IProfileSyncWorkflow> _mockProfileSyncWorkflow = null!;
    private Mock<IDialogService> _mockDialogService = null!;
    private FakeClipboardService _fakeClipboardService = null!;
    private Mock<IPersonaDirectory> _mockPersonaDirectory = null!;
    private FakeConversationStateService _fakeConversationService = null!;
    private Mock<IRelayStateService> _mockRelayStateService = null!;

    private PublicIdentityId _testPersonaId;
    private PeerInvitationPayload _testInvitationPayload = null!;
    private Mock<IDialogContext<AddConnectionDialogParams, AddConnectionDialogResult>> _contextMock = null!;
    private AddConnectionDialogResult? _dialogResult;

    [SetUp]
    public void SetUp()
    {
        _mockCodec = new Mock<IPeerInvitationCodec>(MockBehavior.Strict);
        _mockOutboundWorkflow = new Mock<IOutboundConnectionWorkflow>(MockBehavior.Strict);
        _mockRelayDirectory = new Mock<IRelayDirectory>(MockBehavior.Strict);
        _mockRelayLinkWorkflow = new Mock<IRelayLinkWorkflow>(MockBehavior.Strict);
        _mockScanWorkflow = new Mock<IRelayEndpointScanWorkflow>(MockBehavior.Strict);
        _mockProfileSyncWorkflow = new Mock<IProfileSyncWorkflow>(MockBehavior.Strict);
        _mockDialogService = new Mock<IDialogService>(MockBehavior.Strict);
        _fakeClipboardService = new FakeClipboardService();
        _mockPersonaDirectory = new Mock<IPersonaDirectory>(MockBehavior.Strict);
        _fakeConversationService = new FakeConversationStateService();
        _mockRelayStateService = new Mock<IRelayStateService>(MockBehavior.Strict);

        _testPersonaId = PublicIdentityId.New();
        _testInvitationPayload = new PeerInvitationPayload(
            PublicIdentityId.New(),
            IdentityKey.FromBytes(new byte[32]),
            RelayEndpoint.Parse("127.0.0.1:5100"),
            IdentityKey.FromBytes(Enumerable.Repeat((byte)0x09, 32).ToArray()));

        // Default: the persona is already linked to the invitation's relay, so
        // peer-connect tests skip the join-relay prompt. Tests that exercise the
        // join-first path re-setup ListAsync.
        _mockRelayDirectory
            .Setup(r => r.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new RelayDirectoryEntry(
                    _testInvitationPayload.RelayIdentityId,
                    "Peer Relay",
                    _testInvitationPayload.RelayEndpoint,
                    false,
                    new List<PublicIdentityId> { _testPersonaId })
            });

        _dialogResult = null;
        _contextMock = new Mock<IDialogContext<AddConnectionDialogParams, AddConnectionDialogResult>>();
        _contextMock.SetupGet(c => c.Data).Returns(new AddConnectionDialogParams(_testPersonaId));
        _contextMock.Setup(c => c.Close(It.IsAny<AddConnectionDialogResult>()))
            .Callback<AddConnectionDialogResult>(r => _dialogResult = r);
        _contextMock.Setup(c => c.Cancel())
            .Callback(() => _dialogResult = new AddConnectionDialogResult(OutboundConnectionStatus.Cancelled));
    }

    [TearDown]
    public void TearDown()
    {
        _fakeConversationService.Dispose();
    }

    private AddConnectionDialogViewModel CreateViewModel(bool initializeWithPersona = true)
    {
        _dialogResult = null;
        if (!initializeWithPersona)
        {
            _contextMock = new Mock<IDialogContext<AddConnectionDialogParams, AddConnectionDialogResult>>();
            _contextMock.SetupGet(c => c.Data).Returns(new AddConnectionDialogParams(default));
            _contextMock.Setup(c => c.Close(It.IsAny<AddConnectionDialogResult>()))
                .Callback<AddConnectionDialogResult>(r => _dialogResult = r);
            _contextMock.Setup(c => c.Cancel())
                .Callback(() => _dialogResult = new AddConnectionDialogResult(OutboundConnectionStatus.Cancelled));
        }

        var vm = new AddConnectionDialogViewModel(
            _contextMock.Object,
            _mockCodec.Object,
            _mockOutboundWorkflow.Object,
            _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object,
            _mockScanWorkflow.Object,
            _mockProfileSyncWorkflow.Object,
            _mockDialogService.Object,
            _fakeClipboardService,
            _mockPersonaDirectory.Object,
            _fakeConversationService,
            _mockRelayStateService.Object,
            NullLogger<AddConnectionDialogViewModel>.Instance,
            TimeProvider.System);

        return vm;
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var logger = NullLogger<AddConnectionDialogViewModel>.Instance;
        var time = TimeProvider.System;
        var contextMock = new Mock<IDialogContext<AddConnectionDialogParams, AddConnectionDialogResult>>();
        contextMock.SetupGet(c => c.Data).Returns(new AddConnectionDialogParams(_testPersonaId));

        Action act0 = () => new AddConnectionDialogViewModel(
            null!, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, logger, time);
        Action act1 = () => new AddConnectionDialogViewModel(
            contextMock.Object, null!, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, logger, time);
        Action act2 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, null!, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, logger, time);
        Action act3 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, null!,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, logger, time);
        Action act4 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            null!, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, logger, time);
        Action act4b = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, null!, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, logger, time);
        Action act5 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, null!, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, logger, time);
        Action act6 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, null!,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, logger, time);
        Action act7 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            null!, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, logger, time);
        Action act8 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, null!, _fakeConversationService, _mockRelayStateService.Object, logger, time);
        Action act9 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, null!, _mockRelayStateService.Object, logger, time);
        Action act10 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, null!, time);
        Action act11 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, _mockRelayStateService.Object, logger, null!);
        Action act12 = () => new AddConnectionDialogViewModel(
            contextMock.Object, _mockCodec.Object, _mockOutboundWorkflow.Object, _mockRelayDirectory.Object,
            _mockRelayLinkWorkflow.Object, _mockScanWorkflow.Object, _mockProfileSyncWorkflow.Object, _mockDialogService.Object,
            _fakeClipboardService, _mockPersonaDirectory.Object, _fakeConversationService, null!, logger, time);

        act0.Should().Throw<ArgumentNullException>();
        act1.Should().Throw<ArgumentNullException>();
        act2.Should().Throw<ArgumentNullException>();
        act3.Should().Throw<ArgumentNullException>();
        act4.Should().Throw<ArgumentNullException>();
        act4b.Should().Throw<ArgumentNullException>();
        act5.Should().Throw<ArgumentNullException>();
        act6.Should().Throw<ArgumentNullException>();
        act7.Should().Throw<ArgumentNullException>();
        act8.Should().Throw<ArgumentNullException>();
        act9.Should().Throw<ArgumentNullException>();
        act10.Should().Throw<ArgumentNullException>();
        act11.Should().Throw<ArgumentNullException>();
        act12.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public void DefaultState_HasIdleDefaults()
    {
        var vm = CreateViewModel();

        vm.SelectedTabIndex.Should().Be(0);
        vm.IsProbing.Should().BeFalse();
        _dialogResult.Should().BeNull();
        vm.ErrorMessage.Should().BeNull();
    }

    [TestCase("percolator://invite/abc123", "percolator://invite/abc123")]
    [TestCase("  percolator://invite/abc123  ", "percolator://invite/abc123")]
    [TestCase("PERCOLATOR://INVITE/ABC123", "PERCOLATOR://INVITE/ABC123")]
    [TestCase("invite?id=123", "invite?id=123")]
    public void PeerInvitationInput_TrimsWhitespace_PreservingSchemePrefix(string input, string expected)
    {
        var vm = CreateViewModel();

        vm.PeerInvitationInput = input;

        vm.PeerInvitationInput.Should().Be(expected);
    }

    [TestCase("percolator://127.0.0.1:5100", "127.0.0.1:5100")]
    [TestCase("  percolator://127.0.0.1:5100  ", "127.0.0.1:5100")]
    [TestCase("percolator://10.0.0.1:5100", "10.0.0.1:5100")]
    [TestCase("  PERCOLATOR://10.0.0.1:5100  ", "10.0.0.1:5100")]
    [TestCase("127.0.0.1:5100", "127.0.0.1:5100")]
    public void RelayEndpointInput_CleansesPrefix_Automatically(string input, string expected)
    {
        var vm = CreateViewModel();

        vm.RelayEndpointInput = input;

        vm.RelayEndpointInput.Should().Be(expected);
    }

    [Test]
    public async Task PasteClipboardAsync_RetrievesAndCleansesClipboardText()
    {
        _fakeClipboardService.Text = "  percolator://invite?route=abc&deliv=def  ";

        var vm = CreateViewModel();

        await vm.PasteClipboardCommand.ExecuteAsync(null);

        vm.PeerInvitationInput.Should().Be("percolator://invite?route=abc&deliv=def");
    }

    [Test]
    public async Task SubmitPeerConnectionAsync_WhenInputEmpty_SetsErrorMessage()
    {
        var vm = CreateViewModel();
        vm.PeerInvitationInput = "   ";

        await vm.SubmitPeerConnectionCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Be("Please enter a peer invitation.");
        _dialogResult.Should().BeNull();
    }

    [Test]
    public async Task SubmitPeerConnectionAsync_WhenDecodeFails_SetsErrorMessage()
    {
        _mockCodec
            .Setup(c => c.Decode("corrupted-token"))
            .Returns(DomainResult<PeerInvitationPayload>.Failure(new DomainError("INVALID_INVITATION", "Malformed invitation token.")));

        var vm = CreateViewModel();
        vm.PeerInvitationInput = "corrupted-token";

        await vm.SubmitPeerConnectionCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Be("Malformed invitation token.");
        _dialogResult.Should().BeNull();
    }

    [Test]
    public async Task SubmitPeerConnectionAsync_WhenDirectPeerConnectSucceeds_CompletesWithConnectedStatus()
    {
        _mockCodec
            .Setup(c => c.Decode("valid-token"))
            .Returns(DomainResult<PeerInvitationPayload>.Success(_testInvitationPayload));

        var workflowResult = new OutboundConnectionResult(
            AppOutboundStatus.Connected,
            _testInvitationPayload.IdentityId,
            _testInvitationPayload,
            new Uri("https://127.0.0.1:5100"));

        _mockOutboundWorkflow
            .Setup(p => p.ConnectAsync(
                _testPersonaId,
                _testInvitationPayload,
                TimeSpan.FromSeconds(3),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<OutboundConnectionResult>.Success(workflowResult));

        var vm = CreateViewModel();
        vm.PeerInvitationInput = "valid-token";

        await vm.SubmitPeerConnectionCommand.ExecuteAsync(null);

        _dialogResult.Should().NotBeNull();
        _dialogResult!.Status.Should().Be(OutboundConnectionStatus.Connected);
        _dialogResult.PeerId.Should().Be(_testInvitationPayload.IdentityId);
        _dialogResult.Invitation.Should().Be(_testInvitationPayload);
        vm.ErrorMessage.Should().BeNull();
    }

    [Test]
    public async Task SubmitPeerConnectionAsync_WhenDirectPeerConnectFails_CompletesWithPendingOfflineStatus()
    {
        _mockCodec
            .Setup(c => c.Decode("valid-token"))
            .Returns(DomainResult<PeerInvitationPayload>.Success(_testInvitationPayload));

        var workflowResult = new OutboundConnectionResult(
            AppOutboundStatus.PendingOffline,
            _testInvitationPayload.IdentityId,
            _testInvitationPayload,
            new Uri("https://127.0.0.1:5100"));

        _mockOutboundWorkflow
            .Setup(p => p.ConnectAsync(
                _testPersonaId,
                _testInvitationPayload,
                TimeSpan.FromSeconds(3),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<OutboundConnectionResult>.Success(workflowResult));

        var vm = CreateViewModel();
        vm.PeerInvitationInput = "valid-token";

        await vm.SubmitPeerConnectionCommand.ExecuteAsync(null);

        _dialogResult.Should().NotBeNull("offline peers must not trap the user in a blocking error modal");
        _dialogResult!.Status.Should().Be(OutboundConnectionStatus.PendingOffline);
        _dialogResult.PeerId.Should().Be(_testInvitationPayload.IdentityId);
        _dialogResult.Invitation.Should().Be(_testInvitationPayload);
        vm.ErrorMessage.Should().BeNull("failing the fast offline probe stages background retry without UI error");
        _fakeConversationService.StagedPending.Should().ContainSingle(p => p.PeerId == _testInvitationPayload.IdentityId);
    }

    [Test]
    public async Task SubmitPeerConnectionAsync_WhenWorkflowFails_SetsErrorMessage()
    {
        _mockCodec
            .Setup(c => c.Decode("invalid-endpoint-token"))
            .Returns(DomainResult<PeerInvitationPayload>.Success(_testInvitationPayload));

        _mockOutboundWorkflow
            .Setup(p => p.ConnectAsync(
                _testPersonaId,
                _testInvitationPayload,
                TimeSpan.FromSeconds(3),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<OutboundConnectionResult>.Failure(new DomainError("INVALID_ENDPOINT", "Invalid endpoint format")));

        var vm = CreateViewModel();
        vm.PeerInvitationInput = "invalid-endpoint-token";

        await vm.SubmitPeerConnectionCommand.ExecuteAsync(null);

        _dialogResult.Should().BeNull();
        vm.ErrorMessage.Should().Be("Invalid endpoint format");
    }

    [Test]
    public async Task SubmitPeerConnectionAsync_UnlinkedRelay_PromptsJoin_LinksWithExpectedKey_ThenConnects()
    {
        _mockCodec
            .Setup(c => c.Decode("peer-on-new-relay"))
            .Returns(DomainResult<PeerInvitationPayload>.Success(_testInvitationPayload));

        // Persona has NOT linked the invitation's relay.
        _mockRelayDirectory
            .Setup(r => r.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<RelayDirectoryEntry>());

        var windowHandle = new Mock<global::Percolator.Desktop.Common.Windowing.IWindowHandle>();
        _contextMock.SetupGet(c => c.WindowHandle).Returns(windowHandle.Object);

        DialogRequest? capturedRequest = null;
        global::Percolator.Desktop.Common.Windowing.IWindowHandle? capturedHost = null;
        _mockDialogService
            .Setup(d => d.ShowAsync(
                It.IsAny<DialogRequest>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<global::Percolator.Desktop.Common.Windowing.IWindowHandle?>()))
            .Callback<DialogRequest, CancellationToken, global::Percolator.Desktop.Common.Windowing.IWindowHandle?>(
                (r, _, h) => { capturedRequest = r; capturedHost = h; })
            .ReturnsAsync(DialogResult.Primary);

        _mockRelayLinkWorkflow
            .Setup(w => w.LinkAndBootstrapRemoteRelayAsync(
                _testPersonaId,
                DeviceId.Primary,
                _testInvitationPayload.RelayEndpoint,
                20u,
                _testInvitationPayload.RelaySigningPublicKey,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<RelayDirectoryEntry>.Success(
                new RelayDirectoryEntry(_testInvitationPayload.RelayIdentityId, "Peer Relay",
                    _testInvitationPayload.RelayEndpoint, false,
                    new List<PublicIdentityId> { _testPersonaId })));

        _mockRelayStateService
            .Setup(s => s.LoadRelaysForPersonaAsync(_testPersonaId, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var workflowResult = new OutboundConnectionResult(
            AppOutboundStatus.Connected,
            _testInvitationPayload.IdentityId,
            _testInvitationPayload,
            new Uri("https://127.0.0.1:5100"));
        _mockOutboundWorkflow
            .Setup(p => p.ConnectAsync(
                _testPersonaId, _testInvitationPayload, TimeSpan.FromSeconds(3), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<OutboundConnectionResult>.Success(workflowResult));

        var vm = CreateViewModel();
        vm.PeerInvitationInput = "peer-on-new-relay";
        await vm.SubmitPeerConnectionCommand.ExecuteAsync(null);

        capturedRequest.Should().NotBeNull("an unlinked relay must ask before joining");
        capturedHost.Should().BeSameAs(windowHandle.Object,
            "the prompt must render on the dialog that summoned it");
        _mockRelayLinkWorkflow.Verify(
            w => w.LinkAndBootstrapRemoteRelayAsync(
                _testPersonaId, DeviceId.Primary, _testInvitationPayload.RelayEndpoint, 20u,
                _testInvitationPayload.RelaySigningPublicKey, It.IsAny<CancellationToken>()),
            Times.Once);
        _mockRelayStateService.Verify(
            s => s.LoadRelaysForPersonaAsync(_testPersonaId, It.IsAny<CancellationToken>()),
            Times.Once,
            "the Left Rail must refresh so the newly linked relay is reachable");
        _dialogResult!.Status.Should().Be(OutboundConnectionStatus.Connected);
    }

    [Test]
    public async Task SubmitPeerConnectionAsync_UnlinkedRelay_JoinDeclined_AbortsWithoutLinkOrConnect()
    {
        _mockCodec
            .Setup(c => c.Decode("peer-on-new-relay"))
            .Returns(DomainResult<PeerInvitationPayload>.Success(_testInvitationPayload));

        _mockRelayDirectory
            .Setup(r => r.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<RelayDirectoryEntry>());

        _mockDialogService
            .Setup(d => d.ShowAsync(
                It.IsAny<DialogRequest>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<global::Percolator.Desktop.Common.Windowing.IWindowHandle?>()))
            .ReturnsAsync(DialogResult.None);

        var vm = CreateViewModel();
        vm.PeerInvitationInput = "peer-on-new-relay";
        await vm.SubmitPeerConnectionCommand.ExecuteAsync(null);

        _mockRelayLinkWorkflow.Verify(
            w => w.LinkAndBootstrapRemoteRelayAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<DeviceId>(), It.IsAny<RelayEndpoint>(),
                It.IsAny<uint>(), It.IsAny<IdentityKey?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mockOutboundWorkflow.Verify(
            p => p.ConnectAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<PeerInvitationPayload>(),
                It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _dialogResult.Should().BeNull();
    }

    [Test]
    public async Task SubmitPeerConnectionAsync_UnlinkedRelay_LinkFails_SurfacesErrorWithoutConnect()
    {
        _mockCodec
            .Setup(c => c.Decode("peer-on-new-relay"))
            .Returns(DomainResult<PeerInvitationPayload>.Success(_testInvitationPayload));

        _mockRelayDirectory
            .Setup(r => r.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<RelayDirectoryEntry>());

        _mockDialogService
            .Setup(d => d.ShowAsync(
                It.IsAny<DialogRequest>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<global::Percolator.Desktop.Common.Windowing.IWindowHandle?>()))
            .ReturnsAsync(DialogResult.Primary);

        _mockRelayLinkWorkflow
            .Setup(w => w.LinkAndBootstrapRemoteRelayAsync(
                _testPersonaId, DeviceId.Primary, _testInvitationPayload.RelayEndpoint, 20u,
                It.IsAny<IdentityKey?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<RelayDirectoryEntry>.Failure(
                new DomainError("RELAY_SIGNING_KEY_MISMATCH", "proved key does not match the invitation")));

        var vm = CreateViewModel();
        vm.PeerInvitationInput = "peer-on-new-relay";
        await vm.SubmitPeerConnectionCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Be("proved key does not match the invitation");
        _mockRelayStateService.Verify(
            s => s.LoadRelaysForPersonaAsync(It.IsAny<PublicIdentityId>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mockOutboundWorkflow.Verify(
            p => p.ConnectAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<PeerInvitationPayload>(),
                It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _dialogResult.Should().BeNull();
    }

    [Test]
    public async Task SubmitRelayConnectionAsync_WhenEndpointEmpty_SetsErrorMessage()
    {
        var vm = CreateViewModel();
        vm.RelayEndpointInput = "   ";

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Be("Please enter a relay endpoint (host:port).");
        _dialogResult.Should().BeNull();
    }

    [TestCase("127.0.0.1:")]
    [TestCase("127.0.0.1:99999")]
    [TestCase("127.0.0.1:0")]
    [TestCase("relay://127.0.0.1:5100")]
    [TestCase("https://127.0.0.1:5100")]
    [TestCase("http://127.0.0.1:5100")]
    public async Task SubmitRelayConnectionAsync_WhenEndpointInvalid_SetsErrorMessage(string invalidEndpoint)
    {
        var vm = CreateViewModel();
        vm.RelayEndpointInput = invalidEndpoint;

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().StartWith("Invalid relay endpoint format.");
        _dialogResult.Should().BeNull();
    }

    [Test]
    public void RelayEndpointInput_WhenPercolatorSchemeEntered_StripsSchemePrefix()
    {
        var vm = CreateViewModel();
        vm.RelayEndpointInput = "percolator://127.0.0.1:5100";

        vm.RelayEndpointInput.Should().Be("127.0.0.1:5100");
    }

    private void SetupSuccessfulLinkPath(RelayEndpoint expectedEndpoint)
    {
        _mockRelayDirectory
            .Setup(r => r.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<RelayDirectoryEntry>());

        _mockRelayLinkWorkflow
            .Setup(w => w.LinkAndBootstrapRemoteRelayAsync(
                _testPersonaId,
                DeviceId.Primary,
                expectedEndpoint,
                20u,
                It.IsAny<IdentityKey?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<RelayDirectoryEntry>.Success(
                new RelayDirectoryEntry(PublicIdentityId.New(), "Relay", expectedEndpoint, false,
                    new List<PublicIdentityId> { _testPersonaId })));

        _mockPersonaDirectory
            .Setup(p => p.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new PersonaDirectoryEntry(_testPersonaId, "Alice", false, 0) });

        _mockProfileSyncWorkflow
            .Setup(w => w.PublishOwnProfileAsync(It.IsAny<PublishOwnProfileCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<uint>.Success(1u));
    }

    [Test]
    public async Task SubmitRelayConnectionAsync_WhenNoActivePersona_ListsPersonasAndUsesFirst()
    {
        var expectedEndpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", 5100);
        SetupSuccessfulLinkPath(expectedEndpoint);

        var vm = CreateViewModel(initializeWithPersona: false);
        vm.RelayEndpointInput = "127.0.0.1:5100";

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        _dialogResult.Should().NotBeNull();
        _dialogResult!.Status.Should().Be(OutboundConnectionStatus.RelayAdded);
    }

    [Test]
    public async Task SubmitRelayConnectionAsync_WhenLinkSucceeds_RunsBootstrapWorkflowAndRepublishesProfile()
    {
        var expectedEndpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", 5100);
        SetupSuccessfulLinkPath(expectedEndpoint);

        var vm = CreateViewModel();
        vm.RelayEndpointInput = "127.0.0.1:5100";

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        _dialogResult.Should().NotBeNull();
        _dialogResult!.Status.Should().Be(OutboundConnectionStatus.RelayAdded);
        _dialogResult.RelayEndpoint.Should().Be(expectedEndpoint.ToString());
        vm.ErrorMessage.Should().BeNull();

        _mockRelayLinkWorkflow.Verify(
            w => w.LinkAndBootstrapRemoteRelayAsync(
                _testPersonaId, DeviceId.Primary, expectedEndpoint, 20u,
                It.IsAny<IdentityKey?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _mockProfileSyncWorkflow.Verify(
            w => w.PublishOwnProfileAsync(
                It.Is<PublishOwnProfileCommand>(c => c.OwnerId == _testPersonaId && !c.AdvanceRevision),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task SubmitRelayConnectionAsync_WhenProfilePublishFails_StillCompletesWithRelayAdded()
    {
        var expectedEndpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", 5100);
        SetupSuccessfulLinkPath(expectedEndpoint);
        _mockProfileSyncWorkflow
            .Setup(w => w.PublishOwnProfileAsync(It.IsAny<PublishOwnProfileCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<uint>.Failure(new DomainError("PUBLISH_FAILED", "publish failed")));

        var vm = CreateViewModel();
        vm.RelayEndpointInput = "127.0.0.1:5100";

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        _dialogResult.Should().NotBeNull();
        _dialogResult!.Status.Should().Be(OutboundConnectionStatus.RelayAdded);
    }

    [Test]
    public async Task SubmitRelayConnectionAsync_WhenLinkWorkflowFails_DisplaysError()
    {
        var expectedEndpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", 5100);

        _mockRelayDirectory
            .Setup(r => r.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<RelayDirectoryEntry>());

        _mockRelayLinkWorkflow
            .Setup(w => w.LinkAndBootstrapRemoteRelayAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<DeviceId>(), expectedEndpoint, It.IsAny<uint>(),
                It.IsAny<IdentityKey?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<RelayDirectoryEntry>.Failure(new DomainError("TLS_FAULT", "Remote host rejected TLS handshake.")));

        var vm = CreateViewModel();
        vm.RelayEndpointInput = "127.0.0.1:5100";

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        _dialogResult.Should().BeNull();
        vm.ErrorMessage.Should().Be("Remote host rejected TLS handshake.");
    }

    [Test]
    public async Task SubmitRelayConnectionAsync_WhenPersonaLinkedToOtherRelay_PromptsCrossRelayWarning()
    {
        var expectedEndpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", 5100);
        var otherEndpoint = RelayEndpoint.FromHostAndPort("10.0.0.2", 5200);
        var linkedEntry = new RelayDirectoryEntry(PublicIdentityId.New(), "Other Relay", otherEndpoint, false,
            new List<PublicIdentityId> { _testPersonaId });

        _mockRelayDirectory
            .Setup(r => r.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { linkedEntry });

        var windowHandle = new Mock<global::Percolator.Desktop.Common.Windowing.IWindowHandle>();
        _contextMock.SetupGet(c => c.WindowHandle).Returns(windowHandle.Object);

        DialogRequest? capturedRequest = null;
        global::Percolator.Desktop.Common.Windowing.IWindowHandle? capturedHost = null;
        _mockDialogService
            .Setup(d => d.ShowAsync(
                It.IsAny<DialogRequest>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<global::Percolator.Desktop.Common.Windowing.IWindowHandle?>()))
            .Callback<DialogRequest, CancellationToken, global::Percolator.Desktop.Common.Windowing.IWindowHandle?>(
                (r, _, h) => { capturedRequest = r; capturedHost = h; })
            .ReturnsAsync(DialogResult.Primary);

        _mockRelayLinkWorkflow
            .Setup(w => w.LinkAndBootstrapRemoteRelayAsync(
                _testPersonaId, DeviceId.Primary, expectedEndpoint, 20u,
                It.IsAny<IdentityKey?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<RelayDirectoryEntry>.Success(
                new RelayDirectoryEntry(PublicIdentityId.New(), "Relay", expectedEndpoint, false,
                    new List<PublicIdentityId> { _testPersonaId })));

        _mockPersonaDirectory
            .Setup(p => p.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new PersonaDirectoryEntry(_testPersonaId, "Alice", false, 0) });
        _mockProfileSyncWorkflow
            .Setup(w => w.PublishOwnProfileAsync(It.IsAny<PublishOwnProfileCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<uint>.Success(1u));

        var vm = CreateViewModel();
        vm.RelayEndpointInput = "127.0.0.1:5100";

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        capturedRequest.Should().NotBeNull("HAZ-CROSS-RELAY-IDENTITY-CORRELATION requires a confirmation prompt");
        capturedRequest!.Title.Should().Be("Cross-Relay Identity Correlation");
        capturedHost.Should().BeSameAs(windowHandle.Object,
            "the prompt must render on the dialog that summoned it, not heuristically on MainWindow");
        _dialogResult.Should().NotBeNull();
        _dialogResult!.Status.Should().Be(OutboundConnectionStatus.RelayAdded);
    }

    [Test]
    public async Task SubmitRelayConnectionAsync_WhenCrossRelayWarningDeclined_AbortsWithoutLinking()
    {
        var expectedEndpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", 5100);
        var otherEndpoint = RelayEndpoint.FromHostAndPort("10.0.0.2", 5200);
        var linkedEntry = new RelayDirectoryEntry(PublicIdentityId.New(), "Other Relay", otherEndpoint, false,
            new List<PublicIdentityId> { _testPersonaId });

        _mockRelayDirectory
            .Setup(r => r.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { linkedEntry });

        _mockDialogService
            .Setup(d => d.ShowAsync(
                It.IsAny<DialogRequest>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<global::Percolator.Desktop.Common.Windowing.IWindowHandle?>()))
            .ReturnsAsync(DialogResult.None);

        var vm = CreateViewModel();
        vm.RelayEndpointInput = "127.0.0.1:5100";

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        _dialogResult.Should().BeNull();
        _mockRelayLinkWorkflow.Verify(
            w => w.LinkAndBootstrapRemoteRelayAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<DeviceId>(), It.IsAny<RelayEndpoint>(), It.IsAny<uint>(),
                It.IsAny<IdentityKey?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestCase("::1")]
    [TestCase("10.0.217.7")]
    [TestCase("relay.example.com")]
    [TestCase("percolator://10.0.217.7")]
    public async Task SubmitRelayConnectionAsync_PortlessInput_ShowsScanPrompt(string input)
    {
        var vm = CreateViewModel();
        vm.RelayEndpointInput = input;

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        vm.IsScanPromptVisible.Should().BeTrue();
        vm.ErrorMessage.Should().BeNull();
        _dialogResult.Should().BeNull();
    }

    [Test]
    public async Task EnterPortManually_DismissesScanPrompt()
    {
        var vm = CreateViewModel();
        vm.RelayEndpointInput = "::1";
        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);
        vm.IsScanPromptVisible.Should().BeTrue();

        vm.EnterPortManuallyCommand.Execute(null);

        vm.IsScanPromptVisible.Should().BeFalse();
    }

    [Test]
    public async Task CancelScan_ReturnsToEditing()
    {
        var scanGate = new TaskCompletionSource<DomainResult<IReadOnlyList<RelayScanCandidate>>>();
        _mockScanWorkflow
            .Setup(w => w.ScanAsync(
                It.IsAny<RelayHost>(), It.IsAny<PortRange>(),
                It.IsAny<IProgress<RelayScanProgress>>(), It.IsAny<CancellationToken>()))
            .Returns(scanGate.Task);

        var vm = CreateViewModel();
        vm.RelayEndpointInput = "10.0.217.7";
        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        var scanTask = vm.ConfirmScanCommand.ExecuteAsync(null);
        vm.IsScanning.Should().BeTrue();

        vm.CancelScanCommand.Execute(null);
        scanGate.SetCanceled();

        await scanTask;
        vm.IsScanning.Should().BeFalse();
        vm.ScanResultsText.Should().BeNull();
    }

    [Test]
    public async Task ConfirmScan_SingleCandidate_PreSelectsButWaitsForAddRelay()
    {
        var endpoint = RelayEndpoint.FromHostAndPort("10.0.217.7", 5144);
        SetupSuccessfulLinkPath(endpoint);
        _mockScanWorkflow
            .Setup(w => w.ScanAsync(
                It.IsAny<RelayHost>(), It.IsAny<PortRange>(),
                It.IsAny<IProgress<RelayScanProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<IReadOnlyList<RelayScanCandidate>>.Success(
                new[] { new RelayScanCandidate(endpoint, PublicIdentityId.New()) }));

        var vm = CreateViewModel();
        vm.RelayEndpointInput = "10.0.217.7";
        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);
        await vm.ConfirmScanCommand.ExecuteAsync(null);

        // Single candidate pre-selects and fills the input, but the dialog must NOT
        // submit until the user clicks Add Relay.
        vm.ScanCandidates.Should().ContainSingle();
        vm.SelectedScanCandidate.Should().NotBeNull();
        vm.IsScanResultsVisible.Should().BeTrue();
        vm.RelayEndpointInput.Should().Be("10.0.217.7:5144");
        _dialogResult.Should().BeNull("the scan never submits on the user's behalf");

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);

        _dialogResult.Should().NotBeNull();
        _dialogResult!.Status.Should().Be(OutboundConnectionStatus.RelayAdded);
    }

    [Test]
    public async Task ConfirmScan_MultipleCandidates_NoPreSelection_SubmitBlockedUntilPicked()
    {
        var ep1 = RelayEndpoint.FromHostAndPort("10.0.217.7", 5100);
        var ep2 = RelayEndpoint.FromHostAndPort("10.0.217.7", 5144);
        SetupSuccessfulLinkPath(ep2);
        _mockScanWorkflow
            .Setup(w => w.ScanAsync(
                It.IsAny<RelayHost>(), It.IsAny<PortRange>(),
                It.IsAny<IProgress<RelayScanProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<IReadOnlyList<RelayScanCandidate>>.Success(
                new[]
                {
                    new RelayScanCandidate(ep1, PublicIdentityId.New()),
                    new RelayScanCandidate(ep2, PublicIdentityId.New())
                }));

        var vm = CreateViewModel();
        vm.RelayEndpointInput = "10.0.217.7";
        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);
        await vm.ConfirmScanCommand.ExecuteAsync(null);

        vm.ScanCandidates.Should().HaveCount(2);
        vm.SelectedScanCandidate.Should().BeNull();
        vm.SubmitRelayConnectionCommand.CanExecute(null).Should().BeFalse(
            "a bare host while results are showing must not resubmit into the scan loop");

        vm.SelectedScanCandidate = ((IList<RelayScanCandidateItem>)vm.ScanCandidates)[1];
        vm.RelayEndpointInput.Should().Be("10.0.217.7:5144");
        vm.SubmitRelayConnectionCommand.CanExecute(null).Should().BeTrue();

        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);
        _dialogResult!.Status.Should().Be(OutboundConnectionStatus.RelayAdded);
    }

    [Test]
    public async Task ConfirmScan_NoRelayFound_SetsErrorAndKeepsEditing()
    {
        _mockScanWorkflow
            .Setup(w => w.ScanAsync(
                It.IsAny<RelayHost>(), It.IsAny<PortRange>(),
                It.IsAny<IProgress<RelayScanProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<IReadOnlyList<RelayScanCandidate>>.Failure(
                new DomainError("NO_RELAY_FOUND", "no relay")));

        var vm = CreateViewModel();
        vm.RelayEndpointInput = "10.0.217.7";
        await vm.SubmitRelayConnectionCommand.ExecuteAsync(null);
        await vm.ConfirmScanCommand.ExecuteAsync(null);

        vm.IsScanning.Should().BeFalse();
        vm.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Test]
    public void CancelCommand_SetsCancelledStatusAndClosesDialog()
    {
        var vm = CreateViewModel();

        vm.CancelCommand.Execute(null);

        _dialogResult.Should().NotBeNull();
        _dialogResult!.Status.Should().Be(OutboundConnectionStatus.Cancelled);
    }
}

internal sealed class FakeClipboardService : IClipboardService
{
    public string? Text { get; set; }

    public Task<string?> GetTextAsync() => Task.FromResult(Text);
    public Task SetTextAsync(string text)
    {
        Text = text;
        return Task.CompletedTask;
    }
}
