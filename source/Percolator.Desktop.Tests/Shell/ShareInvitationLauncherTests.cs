// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Shell;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Shell.Services;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public sealed class ShareInvitationLauncherTests
{
    private Mock<ICurrentPersonaService> _currentPersonaMock = null!;
    private Mock<IWindowManager> _windowManagerMock = null!;
    private Mock<ILocalIdentityKeyStore> _identityKeyStoreMock = null!;
    private Mock<IRelayDirectory> _relayDirectoryMock = null!;
    private ShareInvitationLauncher _launcher = null!;
    private PublicIdentityId _personaId;

    [SetUp]
    public void SetUp()
    {
        _personaId = PublicIdentityId.New();
        _currentPersonaMock = new Mock<ICurrentPersonaService>();
        _currentPersonaMock
            .SetupGet(c => c.CurrentPersona)
            .Returns(new ActivePersonaModel(_personaId, "Alice"));
        _windowManagerMock = new Mock<IWindowManager>();
        _identityKeyStoreMock = new Mock<ILocalIdentityKeyStore>();
        _relayDirectoryMock = new Mock<IRelayDirectory>();

        var provider = new Mock<IServiceProvider>(MockBehavior.Strict);
        provider
            .Setup(p => p.GetService(typeof(ILocalIdentityKeyStore)))
            .Returns(_identityKeyStoreMock.Object);
        provider
            .Setup(p => p.GetService(typeof(IRelayDirectory)))
            .Returns(_relayDirectoryMock.Object);
        var scope = new Mock<IServiceScope>(MockBehavior.Strict);
        scope.SetupGet(s => s.ServiceProvider).Returns(provider.Object);
        scope.Setup(s => s.Dispose());
        var scopeFactory = new Mock<IServiceScopeFactory>(MockBehavior.Strict);
        scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);

        _launcher = new ShareInvitationLauncher(
            scopeFactory.Object,
            _currentPersonaMock.Object,
            _windowManagerMock.Object,
            NullLogger<ShareInvitationLauncher>.Instance);
    }

    [Test]
    public async Task ShowAsync_OpensDialogWithIdentityKeyAndLinkedRelays()
    {
        ShareInvitationDialogParams? capturedParams = null;

        var identityKey = IdentityKey.FromBytes(Enumerable.Repeat((byte)0x07, 32).ToArray());
        _identityKeyStoreMock
            .Setup(k => k.GetIdentityPublicKeyAsync(_personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(identityKey);

        var linkedRelay = RelayEndpoint.Parse("127.0.0.1:5100");
        var unlinkedRelay = RelayEndpoint.Parse("127.0.0.1:5152");
        var signingKey = IdentityKey.FromBytes(Enumerable.Repeat((byte)0x09, 32).ToArray());
        _relayDirectoryMock
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RelayDirectoryEntry>
            {
                new(PublicIdentityId.New(), "Linked Hub", linkedRelay, false,
                    new List<PublicIdentityId> { _personaId }, RelaySigningPublicKey: signingKey),
                new(PublicIdentityId.New(), "Unlinked Hub", unlinkedRelay, false,
                    new List<PublicIdentityId>())
            });

        _windowManagerMock
            .Setup(w => w.ShowDialogAsync<ShareInvitationDialogViewModel, ShareInvitationDialogParams>(
                It.IsAny<ShareInvitationDialogParams>(), null))
            .Callback<ShareInvitationDialogParams, Avalonia.Controls.Window?>((p, _) => capturedParams = p)
            .Returns(Task.CompletedTask);

        await _launcher.ShowAsync();

        capturedParams.Should().NotBeNull();
        capturedParams!.IdentityId.Should().Be(_personaId);
        capturedParams.IdentityKey.Should().Be(identityKey);
        capturedParams.RelayEndpoint.Should().Be(linkedRelay);
        capturedParams.AvailableRelays.Should().ContainSingle().Which.Should().Be(linkedRelay);
        capturedParams.RelaySigningKeys.Should().ContainKey(linkedRelay).WhoseValue.Should().Be(signingKey);
    }

    [Test]
    public async Task ShowAsync_WithoutActivePersona_OpensNoDialog()
    {
        _currentPersonaMock.SetupGet(c => c.CurrentPersona).Returns((ActivePersonaModel?)null);

        await _launcher.ShowAsync();

        _windowManagerMock.Verify(
            w => w.ShowDialogAsync<ShareInvitationDialogViewModel, ShareInvitationDialogParams>(
                It.IsAny<ShareInvitationDialogParams>(), It.IsAny<Avalonia.Controls.Window?>()),
            Times.Never);
    }
}
