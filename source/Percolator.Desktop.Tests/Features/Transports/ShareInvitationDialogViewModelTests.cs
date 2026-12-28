// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Percolator.Application.Invitations;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Desktop.Tests.Features.Transports;

[TestFixture]
public sealed class ShareInvitationDialogViewModelTests
{
    private FakePeerInvitationCodec _fakeCodec = null!;
    private FakeClipboardService _fakeClipboard = null!;
    private Mock<Percolator.Desktop.Common.Services.IToastService> _toastServiceMock = null!;
    private FakeQrCodeGenerator _fakeQrGenerator = null!;
    private PublicIdentityId _testIdentityId;
    private IdentityKey _testIdentityKey = null!;
    private RelayEndpoint _relayA = null!;
    private RelayEndpoint _relayB = null!;
    private IdentityKey _signingKeyA = null!;
    private IdentityKey _signingKeyB = null!;

    [SetUp]
    public void SetUp()
    {
        _fakeCodec = new FakePeerInvitationCodec();
        _fakeClipboard = new FakeClipboardService();
        _toastServiceMock = new Mock<Percolator.Desktop.Common.Services.IToastService>();
        _fakeQrGenerator = new FakeQrCodeGenerator();
        _testIdentityId = PublicIdentityId.New();
        _testIdentityKey = IdentityKey.FromBytes(Enumerable.Repeat((byte)0x42, 32).ToArray());
        _relayA = RelayEndpoint.Parse("127.0.0.1:5100");
        _relayB = RelayEndpoint.Parse("127.0.0.1:5200");
        _signingKeyA = IdentityKey.FromBytes(Enumerable.Repeat((byte)0x09, 32).ToArray());
        _signingKeyB = IdentityKey.FromBytes(Enumerable.Repeat((byte)0x0A, 32).ToArray());
    }

    private ShareInvitationDialogParams CreateParams(IdentityKey? identityKey = null) => new(
        IdentityId: _testIdentityId,
        IdentityKey: identityKey ?? _testIdentityKey,
        RelayEndpoint: _relayA,
        AvailableRelays: new List<RelayEndpoint> { _relayA, _relayB },
        RelaySigningKeys: new Dictionary<RelayEndpoint, IdentityKey>
        {
            [_relayA] = _signingKeyA,
            [_relayB] = _signingKeyB
        });

    private (ShareInvitationDialogViewModel Vm, Mock<IDialogContext<ShareInvitationDialogParams>> ContextMock) CreateViewModel(ShareInvitationDialogParams? p = null)
    {
        var contextMock = new Mock<IDialogContext<ShareInvitationDialogParams>>();
        contextMock.SetupGet(c => c.Data).Returns(p ?? CreateParams());
        var vm = new ShareInvitationDialogViewModel(
            contextMock.Object,
            _fakeCodec,
            _fakeClipboard,
            _toastServiceMock.Object,
            _fakeQrGenerator,
            NullLogger<ShareInvitationDialogViewModel>.Instance);
        return (vm, contextMock);
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var logger = NullLogger<ShareInvitationDialogViewModel>.Instance;
        var contextMock = new Mock<IDialogContext<ShareInvitationDialogParams>>();
        contextMock.SetupGet(c => c.Data).Returns(CreateParams());

        Action act0 = () => new ShareInvitationDialogViewModel(null!, _fakeCodec, _fakeClipboard, _toastServiceMock.Object, _fakeQrGenerator, logger);
        Action act1 = () => new ShareInvitationDialogViewModel(contextMock.Object, null!, _fakeClipboard, _toastServiceMock.Object, _fakeQrGenerator, logger);
        Action act2 = () => new ShareInvitationDialogViewModel(contextMock.Object, _fakeCodec, null!, _toastServiceMock.Object, _fakeQrGenerator, logger);
        Action act3 = () => new ShareInvitationDialogViewModel(contextMock.Object, _fakeCodec, _fakeClipboard, null!, _fakeQrGenerator, logger);
        Action act4 = () => new ShareInvitationDialogViewModel(contextMock.Object, _fakeCodec, _fakeClipboard, _toastServiceMock.Object, null!, logger);
        Action act5 = () => new ShareInvitationDialogViewModel(contextMock.Object, _fakeCodec, _fakeClipboard, _toastServiceMock.Object, _fakeQrGenerator, null!);

        act0.Should().Throw<ArgumentNullException>();
        act1.Should().Throw<ArgumentNullException>();
        act2.Should().Throw<ArgumentNullException>();
        act3.Should().Throw<ArgumentNullException>();
        act4.Should().Throw<ArgumentNullException>();
        act5.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public void Initialize_WithIdentityKeyAndLinkedRelay_GeneratesInvitationUrlAndQr()
    {
        var (vm, _) = CreateViewModel();
        using (vm)
        {
            vm.SelectedRelayEndpoint.Should().Be(_relayA);
            vm.AvailableRelays.Should().BeEquivalentTo(new[] { _relayA, _relayB });
            vm.ErrorMessage.Should().BeNull();

            _fakeCodec.LastEncodedPayload.Should().NotBeNull();
            _fakeCodec.LastEncodedPayload!.IdentityId.Should().Be(_testIdentityId);
            _fakeCodec.LastEncodedPayload.IdentityKey.Should().Be(_testIdentityKey);
            _fakeCodec.LastEncodedPayload.RelayEndpoint.Should().Be(_relayA);
            _fakeCodec.LastEncodedPayload.RelaySigningPublicKey.Should().Be(_signingKeyA);

            vm.InvitationUrl.Should().Be("percolator://invite?test=1");
            vm.QrCodePngBytes.Should().NotBeNull();
            vm.QrCodePngBytes.Should().BeEquivalentTo(_fakeQrGenerator.DefaultBytes);
        }
    }

    [Test]
    public void SelectedRelayEndpoint_WhenChanged_ReencodesInvitationForNewRelay()
    {
        var (vm, _) = CreateViewModel();
        using (vm)
        {
            vm.SelectedRelayEndpoint = _relayB;

            _fakeCodec.LastEncodedPayload.Should().NotBeNull();
            _fakeCodec.LastEncodedPayload!.RelayEndpoint.Should().Be(_relayB);
            _fakeCodec.LastEncodedPayload.RelaySigningPublicKey.Should().Be(_signingKeyB);
            vm.ErrorMessage.Should().BeNull();
        }
    }

    [Test]
    public void Initialize_WhenIdentityKeyMissing_SetsErrorMessage()
    {
        var p = new ShareInvitationDialogParams(
            IdentityId: _testIdentityId,
            IdentityKey: null,
            RelayEndpoint: _relayA,
            AvailableRelays: new List<RelayEndpoint> { _relayA, _relayB },
            RelaySigningKeys: new Dictionary<RelayEndpoint, IdentityKey>
            {
                [_relayA] = _signingKeyA,
                [_relayB] = _signingKeyB
            });
        var (vm, _) = CreateViewModel(p);
        using (vm)
        {
            vm.InvitationUrl.Should().BeEmpty();
            vm.QrCodePngBytes.Should().BeNull();
            vm.ErrorMessage.Should().Be("Identity key not found for this persona.");
        }
    }

    [Test]
    public void Initialize_WhenNoRelayLinked_SetsErrorMessage()
    {
        var p = new ShareInvitationDialogParams(
            IdentityId: _testIdentityId,
            IdentityKey: _testIdentityKey,
            RelayEndpoint: null,
            AvailableRelays: Array.Empty<RelayEndpoint>(),
            RelaySigningKeys: new Dictionary<RelayEndpoint, IdentityKey>());

        var (vm, _) = CreateViewModel(p);
        using (vm)
        {
            vm.InvitationUrl.Should().BeEmpty();
            vm.ErrorMessage.Should().Be("Add and link a relay first to generate an invitation link.");
        }
    }

    [Test]
    public void SelectedRelayEndpoint_WhenSigningKeyMissing_SetsErrorMessage()
    {
        var p = new ShareInvitationDialogParams(
            IdentityId: _testIdentityId,
            IdentityKey: _testIdentityKey,
            RelayEndpoint: _relayA,
            AvailableRelays: new List<RelayEndpoint> { _relayA, _relayB },
            RelaySigningKeys: new Dictionary<RelayEndpoint, IdentityKey> { [_relayA] = _signingKeyA });

        var (vm, _) = CreateViewModel(p);
        using (vm)
        {
            vm.SelectedRelayEndpoint = _relayB;

            vm.InvitationUrl.Should().BeEmpty();
            vm.QrCodePngBytes.Should().BeNull();
            vm.ErrorMessage.Should().Be("Relay signing key missing; re-link the relay to generate an invitation.");
        }
    }

    [Test]
    public void UpdateInvitationPayload_WhenCodecThrows_SetsErrorMessage()
    {
        _fakeCodec.ShouldThrowOnEncode = true;
        var (vm, _) = CreateViewModel();
        using (vm)
        {
            vm.ErrorMessage.Should().Be("Failed to generate invitation.");
        }
    }

    [Test]
    public async Task CopyInvitationUrlAsync_WhenUrlIsEmpty_DoesNotInvokeClipboard()
    {
        var (vm, _) = CreateViewModel();
        using (vm)
        {
            vm.InvitationUrl = string.Empty;

            await vm.CopyInvitationUrlAsync();

            _fakeClipboard.Text.Should().BeNull();
            vm.StatusMessage.Should().BeNull();
        }
    }

    [Test]
    public async Task CopyInvitationUrlAsync_WhenUrlPresent_CopiesToClipboardAndSetsStatus()
    {
        var (vm, _) = CreateViewModel();
        using (vm)
        {
            await vm.CopyInvitationUrlAsync();

            _fakeClipboard.Text.Should().Be("percolator://invite?test=1");
            vm.StatusMessage.Should().Be("Invitation link copied to clipboard!");
        }
    }

    [Test]
    public void Close_TriggersDialogContextClose()
    {
        var (vm, contextMock) = CreateViewModel();
        using (vm)
        {
            vm.CloseCommand.Execute(null);

            contextMock.Verify(c => c.Close(), Times.Once());
        }
    }
}

internal sealed class FakePeerInvitationCodec : IPeerInvitationCodec
{
    public PeerInvitationPayload? LastEncodedPayload { get; private set; }
    public bool ShouldThrowOnEncode { get; set; }

    public string Encode(PeerInvitationPayload payload)
    {
        if (ShouldThrowOnEncode)
        {
            throw new InvalidOperationException("Codec encoding error");
        }

        LastEncodedPayload = payload;
        return "percolator://invite?test=1";
    }

    public DomainResult<PeerInvitationPayload> Decode(string invitationString)
    {
        throw new NotImplementedException();
    }
}

internal sealed class FakeQrCodeGenerator : IQrCodeGenerator
{
    public byte[] DefaultBytes { get; } = new byte[] { 0x89, 0x50, 0x4E, 0x47 };

    public byte[] GeneratePngBytes(string content)
    {
        return DefaultBytes;
    }
}
