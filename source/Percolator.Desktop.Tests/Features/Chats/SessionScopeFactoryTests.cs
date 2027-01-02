// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Apps.Chat.Features.Introductions;
using R3;

[TestFixture]
public sealed class SessionScopeFactoryTests
{
    private ServiceProvider _serviceProvider = null!;
    private Mock<ICurrentPersonaService> _personaServiceMock = null!;
    private Subject<ActivePersonaModel?> _personaChangedSubject = null!;
    private SessionScopeFactory _factory = null!;
    private Percolator.Infrastructure.Events.InMemoryEventBus _eventBus = null!;
    private Mock<IChatMessageQueryService> _queryServiceMock = null!;
    private Mock<IFileTransferQueryService> _ftQueryServiceMock = null!;
    private Mock<IFileTransferActionHandler> _actionHandlerMock = null!;

    [SetUp]
    public void SetUp()
    {
        _personaChangedSubject = new Subject<ActivePersonaModel?>();
        _personaServiceMock = new Mock<ICurrentPersonaService>();
        _personaServiceMock.Setup(p => p.CurrentPersona)
            .Returns(new ActivePersonaModel(PublicIdentityId.New(), "Alice"));
        _personaServiceMock.Setup(p => p.CurrentPersonaChanged)
            .Returns(_personaChangedSubject);

        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ICurrentPersonaService>(_personaServiceMock.Object);
        services.AddSingleton(Mock.Of<IChatService>());

        _queryServiceMock = new Mock<IChatMessageQueryService>();
        _queryServiceMock.Setup(q => q.GetMessagesAsync(It.IsAny<ChannelId>(), It.IsAny<MessagePageCursor?>(), It.IsAny<int>(), It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ChatMessageReadModel>());
        services.AddSingleton(_queryServiceMock.Object);

        services.AddSingleton<IConversationStateService>(new FakeConversationStateService());
        services.AddSingleton<IChatDraftStateService>(new ChatDraftStateService(_personaServiceMock.Object, new Percolator.Infrastructure.Events.InMemoryEventBus(NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance), NullLogger<ChatDraftStateService>.Instance));
        services.AddSingleton<ILogger<ChatViewModel>>(NullLogger<ChatViewModel>.Instance);
        services.AddSingleton<ILogger<ChatReloadCoordinator>>(NullLogger<ChatReloadCoordinator>.Instance);
        services.AddSingleton<ILogger<SessionScopeFactory>>(NullLogger<SessionScopeFactory>.Instance);
        _actionHandlerMock = new Mock<IFileTransferActionHandler>();
        services.AddSingleton(_actionHandlerMock.Object);
        _ftQueryServiceMock = new Mock<IFileTransferQueryService>();
        _ftQueryServiceMock.Setup(q => q.GetAllTransfersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<TransferSessionReadModel>());
        services.AddSingleton(_ftQueryServiceMock.Object);
        services.AddSingleton(Mock.Of<IDialogService>());
        services.AddSingleton(Mock.Of<IFilePickerService>());
        services.AddSingleton(Mock.Of<IIntroductionQueryService>());
        services.AddSingleton(Mock.Of<IPeerProfileActionService>());
        services.AddSingleton(Mock.Of<IPersonaAvatarCache>());
        services.AddSingleton(Mock.Of<Percolator.Desktop.Common.Navigation.IShellNavigationStateService>());
        services.AddSingleton(Mock.Of<IPeerContactQueryService>());
        services.AddSingleton(Mock.Of<Percolator.Desktop.Common.Services.IToastService>());
        services.AddSingleton(Mock.Of<Percolator.Desktop.Features.Transports.Services.IRelayStateService>());
        services.AddSingleton<Percolator.PluginSdk.Events.IEventSubscriber>(new Percolator.Infrastructure.Events.InMemoryEventBus(NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance));

        // Wave 3 ctor additions + nested ChatComposerViewModel dependencies.
        services.AddSingleton(Mock.Of<IClipboardService>());
        var settingsRepoMock = new Mock<Percolator.Desktop.Common.Storage.IDesktopSettingsRepository>();
        settingsRepoMock
            .Setup(r => r.GetAppSettingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        services.AddSingleton(settingsRepoMock.Object);
        var inspectorActionsMock = new Mock<Percolator.Desktop.Features.Inspector.Services.IInspectorActionService>();
        inspectorActionsMock
            .Setup(a => a.GetDirectChannelTimerAsync(It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((uint?)null);
        services.AddSingleton(inspectorActionsMock.Object);
        services.AddSingleton(Mock.Of<Percolator.Desktop.Common.Services.ILauncherService>());
        services.AddSingleton<Percolator.Desktop.Features.Chats.Services.ITransferDismissalService>(
            new Percolator.Desktop.Features.Chats.Services.TransferDismissalService(settingsRepoMock.Object));
        services.AddSingleton(Mock.Of<Percolator.Apps.Chat.Features.Media.IRelayedAttachmentUploadService>());
        services.AddSingleton<ILogger<ChatComposerViewModel>>(NullLogger<ChatComposerViewModel>.Instance);
        services.AddTransient(_ => new EmojiPickerViewModel(
            Mock.Of<Percolator.Desktop.Features.Chats.Services.IEmojiCatalogService>(),
            TimeProvider.System));
        services.AddTransient<Func<EmojiPickerViewModel>>(sp => sp.GetRequiredService<EmojiPickerViewModel>);
        services.AddSingleton<Percolator.Desktop.Features.Chats.Services.IChatComposerViewModelFactory,
            Percolator.Desktop.Features.Chats.Services.ChatComposerViewModelFactory>();
        services.AddSingleton(Mock.Of<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>());
        services.AddSingleton(Mock.Of<Percolator.PluginSdk.IBlobStorageService>());

        _serviceProvider = services.BuildServiceProvider();
        var scopeFactory = _serviceProvider.GetRequiredService<IServiceScopeFactory>();

        _eventBus = new Percolator.Infrastructure.Events.InMemoryEventBus(
            NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance);

        _factory = new SessionScopeFactory(
            scopeFactory,
            _personaServiceMock.Object,
            _eventBus,
            NullLogger<SessionScopeFactory>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        _factory.Dispose();
        _eventBus.Dispose();
        _personaChangedSubject.Dispose();
        _serviceProvider.Dispose();
    }

    [Test]
    public void GetOrCreateChatViewModel_ReturnsViewModel_AndCachesInstance()
    {
        var channelId = ChannelId.New();
        var vm1 = _factory.GetOrCreateChatViewModel(channelId);
        var vm2 = _factory.GetOrCreateChatViewModel(channelId);

        vm1.Should().NotBeNull();
        vm2.Should().BeSameAs(vm1);
    }

    [Test]
    public void GetOrCreateChatViewModel_WhenExceedingCapacity5_EvictsLeastRecentlyUsed()
    {
        var channels = new List<ChannelId>();
        var vms = new List<ChatViewModel>();

        // Create 5 chats
        for (int i = 0; i < 5; i++)
        {
            var cid = ChannelId.New();
            channels.Add(cid);
            vms.Add(_factory.GetOrCreateChatViewModel(cid));
        }

        // Access channel 0 again to make it MRU
        _factory.GetOrCreateChatViewModel(channels[0]);

        // Add 6th chat; channel 1 (which was least recently used) should be evicted
        var channel6 = ChannelId.New();
        var vm6 = _factory.GetOrCreateChatViewModel(channel6);

        // When retrieving channel 1 again, it should be re-instantiated (new instance)
        var newVm1 = _factory.GetOrCreateChatViewModel(channels[1]);
        newVm1.Should().NotBeSameAs(vms[1]);

        // When retrieving channel 0, it should still be cached
        var cachedVm0 = _factory.GetOrCreateChatViewModel(channels[0]);
        cachedVm0.Should().BeSameAs(vms[0]);
    }

    [Test]
    public void PersonaChanged_ClearsAllCachedScopes()
    {
        var channelId = ChannelId.New();
        var vm1 = _factory.GetOrCreateChatViewModel(channelId);

        // Persona change triggers ClearAll()
        _personaChangedSubject.OnNext(new ActivePersonaModel(PublicIdentityId.New(), "Bob"));

        var vm2 = _factory.GetOrCreateChatViewModel(channelId);
        vm2.Should().NotBeSameAs(vm1);
    }

    [Test]
    public void EvictChat_RemovesSpecificChannelScope()
    {
        var channelId = ChannelId.New();
        var vm1 = _factory.GetOrCreateChatViewModel(channelId);

        _factory.EvictChat(channelId);

        var vm2 = _factory.GetOrCreateChatViewModel(channelId);
        vm2.Should().NotBeSameAs(vm1);
    }

    [Test]
    public async Task GroupMemberRemoved_ForActivePersona_EvictsChatScope()
    {
        var channelId = ChannelId.New();
        var vm1 = _factory.GetOrCreateChatViewModel(channelId);

        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.GroupMemberRemovedApplicationEvent(
            channelId,
            _personaServiceMock.Object.CurrentPersona!.IdentityId,
            new EpochNumber(2),
            DateTimeOffset.UtcNow));

        _factory.GetOrCreateChatViewModel(channelId).Should().NotBeSameAs(vm1);
    }

    [Test]
    public async Task GroupMemberRemoved_ForOtherMember_KeepsChatScope()
    {
        var channelId = ChannelId.New();
        var vm1 = _factory.GetOrCreateChatViewModel(channelId);

        // A different member's eviction must not tear down our live chat session.
        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.GroupMemberRemovedApplicationEvent(
            channelId,
            PublicIdentityId.New(),
            new EpochNumber(2),
            DateTimeOffset.UtcNow));

        _factory.GetOrCreateChatViewModel(channelId).Should().BeSameAs(vm1);
    }

    [Test]
    public async Task ChannelPayloadAppendedEvent_TriggersMessageReloadOnCachedViewModel()
    {
        var channelId = ChannelId.New();
        var reloadSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _queryServiceMock.Setup(q => q.GetMessagesAsync(
                It.IsAny<ChannelId>(), It.IsAny<MessagePageCursor?>(), It.IsAny<int>(), It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                if (Interlocked.Increment(ref calls) >= 2)
                {
                    reloadSignal.TrySetResult();
                }
            })
            .ReturnsAsync(Array.Empty<ChatMessageReadModel>());

        _ = _factory.GetOrCreateChatViewModel(channelId); // call 1: initial load

        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.ChannelPayloadAppendedEvent(
            channelId,
            PayloadId.New(),
            DateTimeOffset.UtcNow,
            PublicIdentityId.New(),
            PublicIdentityId.New()));

        await reloadSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _queryServiceMock.Verify(q => q.GetMessagesAsync(
            channelId,
            It.IsAny<MessagePageCursor?>(),
            It.IsAny<int>(),
            It.IsAny<ulong>(),
            It.IsAny<CancellationToken>()), Times.AtLeast(2));
    }

    [Test]
    public async Task ChannelPayloadAppendedEvent_ForUncachedChannel_DoesNotQuery()
    {
        var cachedId = ChannelId.New();
        var uncachedId = ChannelId.New();
        var reloadSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _queryServiceMock.Setup(q => q.GetMessagesAsync(
                It.IsAny<ChannelId>(), It.IsAny<MessagePageCursor?>(), It.IsAny<int>(), It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                if (Interlocked.Increment(ref calls) >= 2)
                {
                    reloadSignal.TrySetResult();
                }
            })
            .ReturnsAsync(Array.Empty<ChatMessageReadModel>());

        _ = _factory.GetOrCreateChatViewModel(cachedId); // call 1: initial load

        // Uncached channel first — must enqueue nothing; the cached-channel publish below
        // proves the bus round-trip works, so a missing uncached query is a true negative.
        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.ChannelPayloadAppendedEvent(
            uncachedId,
            PayloadId.New(),
            DateTimeOffset.UtcNow,
            PublicIdentityId.New(),
            PublicIdentityId.New()));

        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.ChannelPayloadAppendedEvent(
            cachedId,
            PayloadId.New(),
            DateTimeOffset.UtcNow,
            PublicIdentityId.New(),
            PublicIdentityId.New()));

        await reloadSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _queryServiceMock.Verify(q => q.GetMessagesAsync(
            uncachedId,
            It.IsAny<MessagePageCursor?>(),
            It.IsAny<int>(),
            It.IsAny<ulong>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    private static TransferSessionReadModel BuildTransfer(
        TransferSessionId sessionId, ChannelId channelId, TransferSessionState state) =>
        new(
            sessionId,
            RootBundleName.Parse("bundle.tar"),
            PublicIdentityId.New(),
            new TransferTopology.IncomingStaged(PublicIdentityId.New()),
            null,
            TotalBundleBytes.FromBytes(1000),
            TotalBundleBytes.FromBytes(500),
            TotalBundleBytes.FromBytes(0),
            SeedRatio.FromMultiplier(0),
            SeedRatio.FromMultiplier(1.0),
            CompletedChunkCount.FromInt(5),
            ChunkCount.FromInt(10),
            TransferBandwidth.FromBytesPerSecond(100),
            TransferBandwidth.FromBytesPerSecond(0),
            StreamCount.Default,
            PeerCount.FromInt(1),
            state,
            TransferRole.Sender,
            DateTimeOffset.UtcNow,
            state == TransferSessionState.Completed ? DateTimeOffset.UtcNow : null,
            channelId);

    [Test]
    public async Task GetOrCreateChatViewModel_LruEvictionSkipsScopeWithInFlightTransfer()
    {
        var channels = new List<ChannelId>();
        var vms = new List<ChatViewModel>();
        for (int i = 0; i < 5; i++)
        {
            var cid = ChannelId.New();
            channels.Add(cid);
            vms.Add(_factory.GetOrCreateChatViewModel(cid));
        }

        // Give the LRU scope (channels[0]) an in-flight transfer on its channel —
        // the exact state ChatViewModel.TeardownTransfersOnLock would cancel on Dispose.
        var sessionId = TransferSessionId.New();
        _ftQueryServiceMock.Setup(q => q.GetAllTransfersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { BuildTransfer(sessionId, channels[0], TransferSessionState.InFlight) });
        await vms[0].RefreshTransfersAsync();

        ((IReadOnlyList<FileTransferItemViewModel>)vms[0].Transfers)
            .Should().ContainSingle(t => t.IsInFlight);

        // Act: a 6th chat forces capacity eviction.
        _factory.GetOrCreateChatViewModel(ChannelId.New());

        // The live-transfer scope survives (transfer not torn down); the next-oldest
        // transfer-free scope (channels[1]) is evicted instead.
        _factory.GetOrCreateChatViewModel(channels[0]).Should().BeSameAs(vms[0]);
        _factory.GetOrCreateChatViewModel(channels[1]).Should().NotBeSameAs(vms[1]);
        _actionHandlerMock.Verify(a => a.CancelTransferAsync(
            sessionId, It.IsAny<TransferTerminationReason>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task GetOrCreateChatViewModel_ScopeBecomesEvictableOnceTransferSettles()
    {
        var channels = new List<ChannelId>();
        var vms = new List<ChatViewModel>();
        for (int i = 0; i < 5; i++)
        {
            var cid = ChannelId.New();
            channels.Add(cid);
            vms.Add(_factory.GetOrCreateChatViewModel(cid));
        }

        var sessionId = TransferSessionId.New();
        _ftQueryServiceMock.Setup(q => q.GetAllTransfersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { BuildTransfer(sessionId, channels[0], TransferSessionState.InFlight) });
        await vms[0].RefreshTransfersAsync();

        // 6th chat: channels[0] survives eviction while the transfer is live (survival
        // asserted in the sibling test; re-requesting it here would promote it to MRU and
        // perturb the eviction order this test verifies next).
        _factory.GetOrCreateChatViewModel(ChannelId.New());

        // Transfer settles (still listed, no longer in-flight/seeding) → scope is
        // eviction-eligible again on the next capacity miss.
        _ftQueryServiceMock.Setup(q => q.GetAllTransfersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { BuildTransfer(sessionId, channels[0], TransferSessionState.Completed) });
        await vms[0].RefreshTransfersAsync();

        _factory.GetOrCreateChatViewModel(ChannelId.New());

        _factory.GetOrCreateChatViewModel(channels[0]).Should().NotBeSameAs(vms[0]);
        // Disposal of the settled scope must not cancel the already-completed transfer.
        _actionHandlerMock.Verify(a => a.CancelTransferAsync(
            sessionId, It.IsAny<TransferTerminationReason>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
