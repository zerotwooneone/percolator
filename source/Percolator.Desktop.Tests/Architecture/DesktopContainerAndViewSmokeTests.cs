// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/implementation-plan.md [DESK-15] before modifying this file.

namespace Percolator.Desktop.Tests.Architecture;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NUnit.Framework;
using Percolator.Application.Connections;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Session;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Inspector.Services;
using Percolator.Desktop.Features.Inspector.ViewModels;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Shell.Services;
using Percolator.Desktop.Features.Shell.ViewModels;
using Percolator.Desktop.Features.Startup.ViewModels;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.PluginSdk;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Infrastructure.Vault;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;
using Unit = R3.Unit;

/// <summary>
/// Stage-2 container + compiled-view construction smoke tests ([DESK-15], WIN-02): the real
/// <see cref="DesktopStage2SessionFactory"/> composes a validating session host over a
/// temporary SQLCipher vault; every session-registered UI State Service and ViewModel must
/// resolve, and every dialog ViewModel must construct via ActivatorUtilities the way
/// <see cref="WindowManager"/> builds them.
/// </summary>
[TestFixture]
public sealed class DesktopContainerAndViewSmokeTests
{
    private string _tempDir = null!;
    private ServiceProvider _stage1Provider = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"percolator_smoke_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var stage1Services = new ServiceCollection();
        stage1Services.AddSingleton(Mock.Of<IWindowHandoffCoordinator>());
        stage1Services.AddSingleton(Mock.Of<IIdenticonGenerator>());
        stage1Services.AddSingleton(Mock.Of<IPortReservationService>());
        stage1Services.AddSingleton(Mock.Of<IClipboardService>());
        stage1Services.AddSingleton(Mock.Of<Percolator.Desktop.Common.Services.IToastService>());
        stage1Services.AddSingleton(Mock.Of<Percolator.Desktop.Common.Services.ILauncherService>());
        stage1Services.AddSingleton(Mock.Of<IDialogService>());
        stage1Services.AddSingleton(Mock.Of<IFilePickerService>());
        stage1Services.AddSingleton(Mock.Of<IImageDownscalerService>());
        stage1Services.AddSingleton(Mock.Of<IPlatformNotificationBridge>());
        stage1Services.AddSingleton(TimeProvider.System);

        _stage1Provider = stage1Services.BuildServiceProvider();
    }

    [TearDown]
    public void TearDown()
    {
        _stage1Provider.Dispose();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, true); } catch { /* sqlite may still hold the file */ }
        }
    }

    private async Task<IAuthenticatedSession> CreateSessionAsync()
    {
        var factory = new DesktopStage2SessionFactory(
            _stage1Provider, new VaultStorageOptions { BaseDirectory = _tempDir });
        var masterKey = MasterKeyHandle.GenerateRandom();
        return await Task.FromResult(factory.CreateSession(masterKey)).ConfigureAwait(false);
    }

    [Test]
    public async Task SessionContainer_ResolvesAllUiStateServicesAndSessionViewModels()
    {
        await using var session = await CreateSessionAsync().ConfigureAwait(false);
        var sp = session.Services;

        // UI State Services ([VM-001]) — every session-registered service resolves.
        sp.GetRequiredService<ICurrentPersonaService>().Should().NotBeNull();
        sp.GetRequiredService<IShellNavigationStateService>().Should().NotBeNull();
        sp.GetRequiredService<IRelayStateService>().Should().NotBeNull();
        sp.GetRequiredService<IInboundRequestStateService>().Should().NotBeNull();
        sp.GetRequiredService<IConversationStateService>().Should().NotBeNull();
        sp.GetRequiredService<IChatDraftStateService>().Should().NotBeNull();
        sp.GetRequiredService<IPeerConnectionService>().Should().NotBeNull();
        sp.GetRequiredService<ISessionScopeFactory>().Should().NotBeNull();
        sp.GetRequiredService<IConversationListQueryService>().Should().NotBeNull();
        sp.GetRequiredService<IChatMessageQueryService>().Should().NotBeNull();
        sp.GetRequiredService<IPeerContactQueryService>().Should().NotBeNull();
        sp.GetRequiredService<IPersonaRelayQueryService>().Should().NotBeNull();
        sp.GetRequiredService<IConversationMuteStateService>().Should().NotBeNull();
        sp.GetRequiredService<IInspectorActionService>().Should().NotBeNull();
        sp.GetRequiredService<IShareInvitationLauncher>().Should().NotBeNull();
        sp.GetRequiredService<Percolator.Desktop.Common.Services.IThemeService>().Should().NotBeNull();
        sp.GetRequiredService<Percolator.Desktop.Features.Transports.Services.IPendingRequestActionService>().Should().NotBeNull();
        sp.GetRequiredService<IIntroductionQueryService>().Should().NotBeNull();
        sp.GetRequiredService<IPeerProfileActionService>().Should().NotBeNull();
        sp.GetRequiredService<IExchangeDirectory>().Should().NotBeNull();
        sp.GetRequiredService<IPersonaDirectory>().Should().NotBeNull();
        sp.GetRequiredService<IDesktopSettingsRepository>().Should().NotBeNull();
        sp.GetRequiredService<IShellWindowGeometryStore>().Should().NotBeNull();
        sp.GetRequiredService<IPersonaAvatarCache>().Should().NotBeNull();
        sp.GetRequiredService<IWindowManager>().Should().NotBeNull();
        sp.GetRequiredService<IQrCodeGenerator>().Should().NotBeNull();
        sp.GetRequiredService<IInboundConnectionWorkflow>().Should().NotBeNull();

        // Scoped session services resolve through a child scope.
        using (var scope = sp.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IOutboundConnectionWorkflow>().Should().NotBeNull();
            scope.ServiceProvider.GetRequiredService<IPeerProfileQueryService>().Should().NotBeNull();
        }

        // Session-registered ViewModels resolve (transient).
        sp.GetRequiredService<IdentityGateViewModel>().Should().NotBeNull();
        sp.GetRequiredService<MainWindowViewModel>().Should().NotBeNull();
        sp.GetRequiredService<TransportsSidebarViewModel>().Should().NotBeNull();
        sp.GetRequiredService<ChatsSidebarViewModel>().Should().NotBeNull();
        sp.GetRequiredService<ProfileInspectorViewModel>().Should().NotBeNull();
        sp.GetRequiredService<PersonaProfileDrawerViewModel>().Should().NotBeNull();

        // ChatViewModel resolves through the session scope factory (LRU-cached per channel).
        var chatVm = sp.GetRequiredService<ISessionScopeFactory>().GetOrCreateChatViewModel(ChannelId.New());
        chatVm.Should().NotBeNull();
    }

    [Test]
    public async Task DialogViewModels_ConstructViaActivatorUtilitiesWithFakeDialogContext()
    {
        await using var session = await CreateSessionAsync().ConfigureAwait(false);

        // Dialog VMs are not DI-registered — WindowManager builds them inside a scoped
        // lifetime via ActivatorUtilities + IDialogContext. Mirror that mechanism.
        using var scope = session.Services.CreateScope();
        var sp = scope.ServiceProvider;

        ActivatorUtilities
            .CreateInstance<AddConnectionDialogViewModel>(
                sp, new FakeDialogContext<AddConnectionDialogParams, AddConnectionDialogResult>(
                    new AddConnectionDialogParams(PublicIdentityId.New())))
            .Should().NotBeNull();

        ActivatorUtilities
            .CreateInstance<ShareInvitationDialogViewModel>(
                sp, new FakeDialogContext<ShareInvitationDialogParams>(
                    new ShareInvitationDialogParams(
                        PublicIdentityId.New(),
                        Percolator.Domain.Identities.ValueObjects.IdentityKey.FromBytes(new byte[32]),
                        default,
                        Array.Empty<Percolator.Domain.Delivery.ValueObjects.RelayEndpoint>(),
                        new System.Collections.Generic.Dictionary<Percolator.Domain.Delivery.ValueObjects.RelayEndpoint, Percolator.Domain.Identities.ValueObjects.IdentityKey>())))
            .Should().NotBeNull();

        ActivatorUtilities
            .CreateInstance<GroupCreationDialogViewModel>(
                sp, new FakeDialogContext<GroupCreationDialogParameter, GroupCreationDialogResult>(
                    new GroupCreationDialogParameter(PublicIdentityId.New(), PublicIdentityId.New())))
            .Should().NotBeNull();

        ActivatorUtilities
            .CreateInstance<QuickSwitcherViewModel>(
                sp, new FakeDialogContext<Unit, QuickSwitcherItemModel?>(Unit.Default))
            .Should().NotBeNull();

        // DI-registered since UIR-04 (no dialog context) — resolves like a normal shell VM.
        sp.GetRequiredService<PendingRequestsPanelViewModel>().Should().NotBeNull();
    }

    /// <summary>Void-returning <see cref="IDialogContext{TData}"/> test double.</summary>
    private sealed class FakeDialogContext<TData> : IDialogContext<TData>
    {
        public FakeDialogContext(TData data) => Data = data;

        public TData Data { get; }
        public bool Closed { get; private set; }
        public bool Cancelled { get; private set; }
        public global::Percolator.Desktop.Common.Windowing.IWindowHandle? WindowHandle => null;

        public void Close() => Closed = true;
        public void Cancel() => Cancelled = true;
    }

    /// <summary>Result-returning <see cref="IDialogContext{TData,TResult}"/> test double.</summary>
    private sealed class FakeDialogContext<TData, TResult> : IDialogContext<TData, TResult>
    {
        public FakeDialogContext(TData data) => Data = data;

        public TData Data { get; }
        public TResult? Result { get; private set; }
        public bool Closed { get; private set; }
        public bool Cancelled { get; private set; }
        public global::Percolator.Desktop.Common.Windowing.IWindowHandle? WindowHandle => null;

        public void Close(TResult result)
        {
            Result = result;
            Closed = true;
        }

        public void Cancel() => Cancelled = true;
    }
}
