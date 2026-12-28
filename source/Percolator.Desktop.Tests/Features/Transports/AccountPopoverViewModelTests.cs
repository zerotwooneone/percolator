// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Transports;

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Shell.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

[TestFixture]
public sealed class AccountPopoverViewModelTests
{
    private Mock<IThemeService> _themeServiceMock = null!;
    private Mock<ICurrentPersonaService> _currentPersonaServiceMock = null!;
    private Mock<IShareInvitationLauncher> _shareInvitationLauncherMock = null!;
    private Mock<IWindowManager> _windowManagerMock = null!;
    private Mock<IWindowHandoffCoordinator> _handoffCoordinatorMock = null!;
    private ShellNavigationStateService _navigationService = null!;
    private Mock<IToastService> _toastServiceMock = null!;
    private ReactiveProperty<AppTheme> _themeCurrent = null!;
    private Subject<ActivePersonaModel?> _currentPersonaChanged = null!;
    private Subject<IReadOnlyList<ActivePersonaModel>> _activePersonasChanged = null!;
    private ActivePersonaModel _personaModel = null!;
    private PublicIdentityId _personaId;
    private SynchronizationContext? _previousSyncContext;

    private sealed class ImmediateSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
        public override void Send(SendOrPostCallback d, object? state) => d(state);
    }

    [SetUp]
    public void SetUp()
    {
        _previousSyncContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new ImmediateSynchronizationContext());

        _personaId = PublicIdentityId.New();
        _personaModel = new ActivePersonaModel(_personaId, "Alice");

        _themeCurrent = new ReactiveProperty<AppTheme>(AppTheme.Dark);
        _themeServiceMock = new Mock<IThemeService>();
        _themeServiceMock.SetupGet(t => t.Current).Returns(_themeCurrent);
        _themeServiceMock.Setup(t => t.SetThemeAsync(It.IsAny<AppTheme>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _toastServiceMock = new Mock<IToastService>();

        _currentPersonaChanged = new Subject<ActivePersonaModel?>();
        _activePersonasChanged = new Subject<IReadOnlyList<ActivePersonaModel>>();
        _currentPersonaServiceMock = new Mock<ICurrentPersonaService>();
        _currentPersonaServiceMock.SetupGet(c => c.CurrentPersona).Returns(_personaModel);
        _currentPersonaServiceMock.SetupGet(c => c.CurrentPersonaChanged).Returns(_currentPersonaChanged);
        _currentPersonaServiceMock.SetupGet(c => c.ActivePersonas)
            .Returns(new List<ActivePersonaModel> { _personaModel });
        _currentPersonaServiceMock.SetupGet(c => c.ActivePersonasChanged).Returns(_activePersonasChanged);

        _shareInvitationLauncherMock = new Mock<IShareInvitationLauncher>();
        _windowManagerMock = new Mock<IWindowManager>();
        _handoffCoordinatorMock = new Mock<IWindowHandoffCoordinator>();
        _navigationService = new ShellNavigationStateService(
            new Percolator.Infrastructure.Events.InMemoryEventBus(
                NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance),
            NullLogger<ShellNavigationStateService>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
        _navigationService.Dispose();
        _themeCurrent.Dispose();
        _currentPersonaChanged.Dispose();
        _activePersonasChanged.Dispose();
    }

    private AccountPopoverViewModel CreateViewModel() =>
        new(
            _themeServiceMock.Object,
            _currentPersonaServiceMock.Object,
            _shareInvitationLauncherMock.Object,
            _windowManagerMock.Object,
            _handoffCoordinatorMock.Object,
            _navigationService,
            _toastServiceMock.Object,
            NullLogger<AccountPopoverViewModel>.Instance);

    [Test]
    public void Ctor_MirrorsServiceThemeAndPersonaState()
    {
        _themeCurrent.Value = AppTheme.HighContrast;
        using var vm = CreateViewModel();

        vm.SelectedTheme.Theme.Should().Be(AppTheme.HighContrast);
        vm.CurrentPersona.Should().Be(_personaModel);
        vm.ActivePersonas.Should().ContainSingle().Which.Should().Be(_personaModel);
        vm.HasMultipleActivePersonas.Should().BeFalse();
    }

    [Test]
    public void SelectedTheme_ServiceUpdateFlowsIntoSelector()
    {
        using var vm = CreateViewModel();

        _themeCurrent.Value = AppTheme.Light;

        vm.SelectedTheme.Theme.Should().Be(AppTheme.Light);
        // round-trip guard: reflecting a service change must not re-trigger a persist call
        _themeServiceMock.Verify(
            t => t.SetThemeAsync(It.IsAny<AppTheme>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public void SelectedTheme_UserSelection_CallsSetThemeAsync()
    {
        using var vm = CreateViewModel();

        vm.SelectedTheme = vm.Themes.First(o => o.Theme == AppTheme.HighContrast);

        _themeServiceMock.Verify(
            t => t.SetThemeAsync(AppTheme.HighContrast, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task SelectedTheme_PersistFailure_WarnsUserViaToast()
    {
        _themeServiceMock
            .Setup(t => t.SetThemeAsync(AppTheme.Light, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var toastShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _toastServiceMock
            .Setup(t => t.Show(It.Is<string>(m => m.Contains("could not be saved")), ToastKind.Warning))
            .Callback(() => toastShown.TrySetResult());
        using var vm = CreateViewModel();

        vm.SelectedTheme = vm.Themes.First(o => o.Theme == AppTheme.Light);
        await toastShown.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _toastServiceMock.Verify(
            t => t.Show(It.Is<string>(m => m.Contains("could not be saved")), ToastKind.Warning),
            Times.Once);
    }

    [Test]
    public void ActivePersonasChanged_RefreshesSwitcherVisibility()
    {
        var second = new ActivePersonaModel(PublicIdentityId.New(), "Bob");
        using var vm = CreateViewModel();

        _activePersonasChanged.OnNext(
            new List<ActivePersonaModel> { _personaModel, second });

        vm.HasMultipleActivePersonas.Should().BeTrue();
        vm.ActivePersonas.Should().HaveCount(2);
    }

    [Test]
    public void SwitchPersona_ClearsSelectionAndDelegates()
    {
        var otherId = PublicIdentityId.New();
        _navigationService.SelectConversation(ChannelId.New());
        using var vm = CreateViewModel();

        vm.SwitchPersonaCommand.Execute(otherId);

        _navigationService.SelectedConversationId.CurrentValue.Should().BeNull();
        _currentPersonaServiceMock.Verify(c => c.SelectPersonaById(otherId), Times.Once);
    }

    [Test]
    public void SwitchPersona_ForCurrentPersona_IsNoOp()
    {
        using var vm = CreateViewModel();

        vm.SwitchPersonaCommand.Execute(_personaId);

        _currentPersonaServiceMock.Verify(
            c => c.SelectPersonaById(It.IsAny<PublicIdentityId>()), Times.Never);
    }

    [Test]
    public async Task LockSession_DelegatesToHandoffCoordinator()
    {
        using var vm = CreateViewModel();

        await vm.LockSessionCommand.ExecuteAsync(null);

        _handoffCoordinatorMock.Verify(
            h => h.LockSessionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task OpenShareInvitation_DelegatesToLauncher()
    {
        using var vm = CreateViewModel();

        await vm.OpenShareInvitationCommand.ExecuteAsync(null);

        _shareInvitationLauncherMock.Verify(
            l => l.ShowAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
}
