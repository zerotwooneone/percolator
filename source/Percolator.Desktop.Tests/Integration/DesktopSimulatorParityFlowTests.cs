// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/implementation-plan.md [DESK-15] before modifying this file.

#if WINDOWS

namespace Percolator.Desktop.Tests.Integration;

using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NUnit.Framework;
using Percolator.Application.Connections;
using Percolator.Application.Delivery;
using Percolator.Application.Identities;
using Percolator.Application.Invitations;
using Percolator.Application.Ports;
using Percolator.Application.Profiles.Events;
using Percolator.Application.Session.Ports;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Session;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Inspector.ViewModels;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Shell.ViewModels;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Vault;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// End-to-end two-persona relayed parity suite ([DESK-15]) driving the real Stage-2 Desktop
/// session container — no Percolator.Simulator reference, no Task.Delay. Two isolated vaults
/// (Alice hosts a self-hosted Exchange in-process; Bob links + connects) converge on
/// event-driven R3/TaskCompletionSource signals only.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class DesktopSimulatorParityFlowTests
{
    private static readonly TimeSpan ConvergeTimeout = TimeSpan.FromSeconds(60);

    private string _rootDir = null!;
    private ServiceProvider _stage1 = null!;
    private PortReservationService _ports = null!;
    private readonly List<IPortLease> _leases = new();
    private readonly List<IAuthenticatedSession> _sessions = new();

    [SetUp]
    public void SetUp()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"percolator_parity_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);

        _ports = new PortReservationService(rangeStart: 5100, rangeEnd: 5199);
        var stage1Services = new ServiceCollection();
        stage1Services.AddSingleton(Mock.Of<IWindowHandoffCoordinator>());
        stage1Services.AddSingleton<IIdenticonGenerator>(new IdenticonGenerator());
        stage1Services.AddSingleton<IPortReservationService>(_ports);
        stage1Services.AddSingleton(Mock.Of<IClipboardService>());
        stage1Services.AddSingleton(Mock.Of<Percolator.Desktop.Common.Services.IToastService>());
        stage1Services.AddSingleton(Mock.Of<Percolator.Desktop.Common.Services.ILauncherService>());
        stage1Services.AddSingleton(Mock.Of<IDialogService>());
        stage1Services.AddSingleton(Mock.Of<IFilePickerService>());
        stage1Services.AddSingleton<IImageDownscalerService>(new ImageDownscalerService());
        stage1Services.AddSingleton(Mock.Of<IPlatformNotificationBridge>());
        stage1Services.AddSingleton(TimeProvider.System);
        _stage1 = stage1Services.BuildServiceProvider();
    }

    [TearDown]
    public async Task TearDown()
    {
        foreach (var session in _sessions)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        _sessions.Clear();
        foreach (var lease in _leases)
        {
            lease.Dispose();
        }

        _stage1.Dispose();
        if (Directory.Exists(_rootDir))
        {
            try { Directory.Delete(_rootDir, true); } catch { /* sqlite may still hold files */ }
        }
    }

    [Test]
    public async Task TwoPersonaRelayedParityFlow_EndToEnd()
    {
        Mark("P1");
        // ── Phase 1: Alice — persona + self-hosted Exchange + launch bootstrap ──────────
        var aliceAvatar = CreateTestPng(256);
        var alice = await CreatePersonaSessionAsync("vaultA", "Alice", "Alice's bio", aliceAvatar)
            .ConfigureAwait(false);

        var aliceExchangeDir = alice.Get<IExchangeDirectory>();
        var aliceLease = await _ports.AcquireAsync(_ports.RangeStart).ConfigureAwait(false);
        aliceLease.Should().NotBeNull("a loopback port must be leasable for Alice's exchange");
        _leases.Add(aliceLease!);

        var aliceExchange = await aliceExchangeDir
            .CreateSelfHostedAsync("Alice Hub", aliceLease!.Port, new[] { alice.PersonaId })
            .ConfigureAwait(false);
        var boundPort = await aliceExchangeDir
            .StartSelfHostedEndpointAsync(new ExchangeLaunchDescriptor(
                aliceExchange.RelayIdentityId, aliceExchange.DisplayName,
                aliceLease.Port, aliceLease))
            .ConfigureAwait(false);
        boundPort.Should().Be(aliceLease.Port);

        var provision = await aliceExchangeDir
            .ProvisionLinkedMailboxesAsync(new[] { alice.PersonaId })
            .ConfigureAwait(false);
        provision.IsSuccess.Should().BeTrue(provision.IsFailure ? provision.Error.Description : null);
        await ActivateSessionAsync(alice, "Alice").ConfigureAwait(false);

        Mark("P2");
        // ── Phase 2: Alice generates the v3 invite URI via ShareInvitationDialogViewModel ──
        var inviteUri = await BuildInvitationUriAsync(alice, aliceExchange).ConfigureAwait(false);
        inviteUri.Should().StartWith("percolator://");

        Mark("P3");
        // ── Phase 3: Bob — persona, relay link, invitation connect ───────────────────────
        var bob = await CreatePersonaSessionAsync("vaultB", "Bob", "Bob's bio", null)
            .ConfigureAwait(false);
        await ActivateSessionAsync(bob, "Bob").ConfigureAwait(false);

        using (var scope = bob.Session.Services.CreateScope())
        {
            var addConnection = ActivatorUtilities.CreateInstance<AddConnectionDialogViewModel>(
                scope.ServiceProvider,
                new FakeDialogContext<AddConnectionDialogParams, AddConnectionDialogResult>(new AddConnectionDialogParams(bob.PersonaId)));
            addConnection.Initialize(new AddConnectionDialogParams(bob.PersonaId));

            // Link Bob's persona to Alice's exchange endpoint.
            addConnection.RelayEndpointInput = aliceExchange.Endpoint;
            await addConnection.SubmitRelayConnectionCommand.ExecuteAsync(null).ConfigureAwait(false);
            addConnection.ErrorMessage.Should().BeNull("relay link bootstrap must succeed");

            // Connect to Alice via her v3 invitation URI.
            addConnection.PeerInvitationInput = inviteUri;
            var peerContext = new FakeDialogContext<AddConnectionDialogParams, AddConnectionDialogResult>(new AddConnectionDialogParams(bob.PersonaId));
            await addConnection.SubmitPeerConnectionCommand.ExecuteAsync(null).ConfigureAwait(false);
            addConnection.ErrorMessage.Should().BeNull("invitation connect must be accepted for dispatch");
        }

        Mark("P4");
        // ── Phase 4: Alice observes + accepts Bob's quarantined request ──────────────────
        var aliceInbound = alice.Get<IInboundRequestStateService>();
        await WaitUntilAsync(
            () => aliceInbound.PendingCount.CurrentValue > 0,
            "Alice observes Bob's quarantined inbound request")
            .ConfigureAwait(false);

        using (var scope = alice.Session.Services.CreateScope())
        {
            var panel = ActivatorUtilities.CreateInstance<PendingRequestsPanelViewModel>(
                scope.ServiceProvider);
            await panel.InitializeAsync(alice.PersonaId).ConfigureAwait(false);

            var bobRequest = panel.Requests.FirstOrDefault(r => r.RequesterId == bob.PersonaId);
            bobRequest.Should().NotBeNull("Bob's request must be staged for Alice");
            await panel.AcceptRequestAsync(bobRequest).ConfigureAwait(false);
            panel.ErrorMessage.Should().BeNull();
        }

        Mark("P5");
        // ── Phase 5: both sides converge on an active direct conversation ────────────────
        var aliceConversations = alice.Get<IConversationStateService>();
        var bobConversations = bob.Get<IConversationStateService>();
        await aliceConversations.LoadConversationsForPersonaAsync(alice.PersonaId).ConfigureAwait(false);
        await bobConversations.LoadConversationsForPersonaAsync(bob.PersonaId).ConfigureAwait(false);
        await WaitUntilAsync(
            () => aliceConversations.Conversations.Any(c =>
                c.Kind == ConversationChannelKind.Direct && c.PeerOrGroupId == bob.PersonaId),
            "Alice converges on the active 1:1 conversation with Bob")
            .ConfigureAwait(false);
        await WaitUntilAsync(
            () => bobConversations.Conversations.Any(c =>
                c.Kind == ConversationChannelKind.Direct && c.PeerOrGroupId == alice.PersonaId),
            "Bob converges on the active 1:1 conversation with Alice")
            .ConfigureAwait(false);

        var aliceChannelId = aliceConversations.Conversations
            .First(c => c.Kind == ConversationChannelKind.Direct && c.PeerOrGroupId == bob.PersonaId)
            .ConversationId!.Value;
        var bobChannelId = bobConversations.Conversations
            .First(c => c.Kind == ConversationChannelKind.Direct && c.PeerOrGroupId == alice.PersonaId)
            .ConversationId!.Value;

        Mark("P6");
        // ── Phase 6: Bob decrypts Alice's PNG avatar via the persona avatar cache ────────
        var bobAvatarCache = bob.Get<IPersonaAvatarCache>();
        await WaitUntilAsync(
            () =>
            {
                var png = bobAvatarCache.GetPeerAvatarAsync(bob.PersonaId, alice.PersonaId)
                    .GetAwaiter().GetResult();
                return png is { Length: > 0 };
            },
            "Bob decrypts Alice's propagated PNG avatar")
            .ConfigureAwait(false);
        (await bobAvatarCache.GetPeerAvatarAsync(bob.PersonaId, alice.PersonaId).ConfigureAwait(false))
            .Should().Equal(aliceAvatar);

        Mark("P7");
        // ── Phase 7: bidirectional 1:1 messages via ChatViewModel.SendMessageCommand ────
        var bobPayloadWait = WaitForEventAsync<ChannelPayloadAppendedEvent>(
            bob.Get<IEventSubscriber>(),
            e => e.ChannelId == bobChannelId && e.SenderIdentityId == alice.PersonaId,
            "Bob receives Alice's direct message");
        var aliceChat = alice.Get<ISessionScopeFactory>().GetOrCreateChatViewModel(aliceChannelId);
        aliceChat.Composer.ComposerText = "hello bob";
        await aliceChat.Composer.SendMessageCommand.ExecuteAsync(null).ConfigureAwait(false);
        await bobPayloadWait.ConfigureAwait(false);

        var alicePayloadWait = WaitForEventAsync<ChannelPayloadAppendedEvent>(
            alice.Get<IEventSubscriber>(),
            e => e.ChannelId == aliceChannelId && e.SenderIdentityId == bob.PersonaId,
            "Alice receives Bob's reply");
        var bobChat = bob.Get<ISessionScopeFactory>().GetOrCreateChatViewModel(bobChannelId);
        bobChat.Composer.ComposerText = "hello alice";
        await bobChat.Composer.SendMessageCommand.ExecuteAsync(null).ConfigureAwait(false);
        await alicePayloadWait.ConfigureAwait(false);

        var bobTranscript = await bob.Get<IChatMessageQueryService>()
            .GetMessagesAsync(bobChannelId, null, 50, NowMs())
            .ConfigureAwait(false);
        bobTranscript.Should().Contain(m => m.Content == "hello bob");

        Mark("P8");
        // ── Phase 8: Alice profile update propagates to Bob ─────────────────────────────
        var bobProfileWait = WaitForEventAsync<PeerProfileUpdatedApplicationEvent>(
            bob.Get<IEventSubscriber>(),
            e => e.PeerId == alice.PersonaId,
            "Bob receives Alice's profile revision");
        var drawer = alice.Get<PersonaProfileDrawerViewModel>();
        drawer.DisplayName = "Alice Cooper";
        drawer.StatusBio = "Updated bio";
        await drawer.SaveProfileCommand.ExecuteAsync(null).ConfigureAwait(false);
        await bobProfileWait.ConfigureAwait(false);

        Mark("P9");
        // ── Phase 9: group invite → accept → group messages ─────────────────────────────
        var aliceRelayId = new PublicIdentityId(aliceExchange.RelayIdentityId);
        var bobGroupInviteWait = WaitUntilAsync(
            () => bob.Get<IInboundRequestStateService>().GroupInvites.Any(i => i.GroupName == "Parity Group"),
            "Bob observes Alice's group invitation");
        using (var scope = alice.Session.Services.CreateScope())
        {
            var groupDialog = ActivatorUtilities.CreateInstance<GroupCreationDialogViewModel>(
                scope.ServiceProvider,
                new FakeDialogContext<GroupCreationDialogParameter, GroupCreationDialogResult>(
                    new GroupCreationDialogParameter(alice.PersonaId, aliceRelayId)));
            await WaitUntilAsync(() => groupDialog.Contacts.Count > 0 || !groupDialog.IsLoading,
                "group dialog contact load");
            groupDialog.ErrorMessage.Should().BeNull();
            var bobContact = groupDialog.Contacts.FirstOrDefault(c => c.IdentityId == bob.PersonaId);
            bobContact.Should().NotBeNull("Bob must be selectable as a group member");
            bobContact!.IsSelected = true;
            groupDialog.GroupName = "Parity Group";
            await groupDialog.CreateGroupCommand.ExecuteAsync(null).ConfigureAwait(false);
            groupDialog.ErrorMessage.Should().BeNull();
        }
        await bobGroupInviteWait.ConfigureAwait(false);

        // Alice's roster must show Bob active before she encrypts: SKDMs fan out to
        // ActiveMembers only, so sending while Alice is still at epoch 0 (Bob 'Invited')
        // produces a group payload Bob can never decrypt. Arm the sync event before the
        // accept so the epoch-bump reconcile cannot be missed.
        await WaitUntilAsync(
            () => aliceConversations.Conversations.Any(c =>
                c.Kind == ConversationChannelKind.Group),
            "Alice converges on the created group channel")
            .ConfigureAwait(false);
        var aliceGroupChannelId = aliceConversations.Conversations
            .First(c => c.Kind == ConversationChannelKind.Group).ConversationId!.Value;
        var nextRosterProbe = DateTime.MinValue;
        async Task<IReadOnlyList<GroupMemberReadModel>> ReadAliceGroupMembersAsync()
        {
            using var probeScope = alice.Session.Services.CreateScope();
            return await probeScope.ServiceProvider
                .GetRequiredService<IGroupMemberQueryService>()
                .GetGroupMembersAsync(aliceGroupChannelId)
                .ConfigureAwait(false);
        }
        var aliceRosterPoll = WaitUntilAsync(() =>
        {
            if (DateTime.UtcNow < nextRosterProbe) return false;
            nextRosterProbe = DateTime.UtcNow + TimeSpan.FromMilliseconds(250);
            var members = ReadAliceGroupMembersAsync().GetAwaiter().GetResult();
            return members.Any(m => m.MemberId == bob.PersonaId && m.State is MembershipState.Active);
        }, "Alice's local roster shows Bob as an active member",
            () =>
            {
                var members = ReadAliceGroupMembersAsync().GetAwaiter().GetResult();
                var states = string.Join(",", members.Select(m => $"{m.MemberId.Value}:{m.State.GetType().Name}"));
                return $"alice members=[{states}]";
            },
            TimeSpan.FromSeconds(120));

        using (var scope = bob.Session.Services.CreateScope())
        {
            var bobPanel = ActivatorUtilities.CreateInstance<PendingRequestsPanelViewModel>(
                scope.ServiceProvider);
            await bobPanel.InitializeAsync(bob.PersonaId).ConfigureAwait(false);
            var invite = bobPanel.GroupInvites.FirstOrDefault(i => i.GroupName == "Parity Group");
            invite.Should().NotBeNull();
            await bobPanel.AcceptGroupInviteAsync(invite).ConfigureAwait(false);
            bobPanel.ErrorMessage.Should().BeNull();
        }

        await WaitUntilAsync(
            () => bobConversations.Conversations.Any(c =>
                c.Kind == ConversationChannelKind.Group),
            "Bob converges on the accepted group channel")
            .ConfigureAwait(false);
        await aliceRosterPoll.ConfigureAwait(false);
        var bobGroupChannelId = bobConversations.Conversations
            .First(c => c.Kind == ConversationChannelKind.Group).ConversationId!.Value;

        var bobGroupMsgWait = WaitForEventAsync<ChannelPayloadAppendedEvent>(
            bob.Get<IEventSubscriber>(),
            e => e.ChannelId == bobGroupChannelId && e.SenderIdentityId == alice.PersonaId,
            "Bob receives Alice's group message");
        var aliceGroupChat = alice.Get<ISessionScopeFactory>().GetOrCreateChatViewModel(aliceGroupChannelId);
        aliceGroupChat.Composer.ComposerText = "group hello";
        await aliceGroupChat.Composer.SendMessageCommand.ExecuteAsync(null).ConfigureAwait(false);
        await bobGroupMsgWait.ConfigureAwait(false);

        Mark("P10");
        // ── Phase 10: identical 60-digit safety numbers + verify ────────────────────────
        var aliceInspector = alice.Get<ProfileInspectorViewModel>();
        var bobInspector = bob.Get<ProfileInspectorViewModel>();
        alice.Get<IShellNavigationStateService>()
            .OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, bob.PersonaId));
        bob.Get<IShellNavigationStateService>()
            .OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, alice.PersonaId));
        await WaitUntilAsync(
            () => !string.IsNullOrEmpty(aliceInspector.DirectPeer?.FormattedSafetyNumber) &&
                  !string.IsNullOrEmpty(bobInspector.DirectPeer?.FormattedSafetyNumber),
            "both inspectors materialize safety numbers")
            .ConfigureAwait(false);

        var aliceSafety = DigitsOnly(aliceInspector.DirectPeer!.FormattedSafetyNumber!);
        var bobSafety = DigitsOnly(bobInspector.DirectPeer!.FormattedSafetyNumber!);
        aliceSafety.Should().HaveLength(60).And.Be(bobSafety,
            "both sides must compute the identical 60-digit safety number");

        // The inspector CheckBox two-way-binds IsMarkedVerified before running the
        // command — the toggle persists whatever the property holds at execute time.
        aliceInspector.IsMarkedVerified = true;
        await aliceInspector.ToggleVerifiedCommand.ExecuteAsync(null).ConfigureAwait(false);
        await WaitUntilAsync(
            () => aliceInspector.DirectPeer?.VerificationStatus ==
                  IdentityVerificationStatus.Verified,
            "Bob is marked verified on Alice's inspector")
            .ConfigureAwait(false);

        Mark("P11");
        // ── Phase 11: full deletion — peer, relay link, persona — zero rows remain ──────
        var peerDeletion = alice.Get<IPeerDeletionWorkflow>();
        (await peerDeletion.DeletePeerAsync(alice.PersonaId, bob.PersonaId).ConfigureAwait(false))
            .IsSuccess.Should().BeTrue();
        var relayDeletion = alice.Get<IRelayDeletionWorkflow>();
        (await relayDeletion.UnlinkPersonaFromRelayAsync(
                alice.PersonaId, aliceRelayId, purgeOrDeleteMailbox: true).ConfigureAwait(false))
            .IsSuccess.Should().BeTrue();
        var personaDeletion = alice.Get<IPersonaDeletionWorkflow>();
        (await personaDeletion.DeletePersonaAsync(
                alice.PersonaId, deleteRemoteRelayAccounts: true).ConfigureAwait(false))
            .IsSuccess.Should().BeTrue();

        var dbFactory = alice.Get<IDbContextFactory<PercolatorDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false))
        {
            (await db.IdentityProfiles.CountAsync(p => p.Id == alice.PersonaId.Value).ConfigureAwait(false))
                .Should().Be(0);
            (await db.PeerContacts.CountAsync(c => c.OwnerIdentityId == alice.PersonaId.Value).ConfigureAwait(false))
                .Should().Be(0);
            (await db.ChatChannelMembers.CountAsync(m => m.MemberIdentityId == alice.PersonaId.Value).ConfigureAwait(false))
                .Should().Be(0);
            (await db.VaultIdentityKeys.CountAsync(k => k.Id == alice.PersonaId.Value).ConfigureAwait(false))
                .Should().Be(0);
        }
    }

    // ── Session plumbing ───────────────────────────────────────────────────────────────

    private async Task<TestSession> CreatePersonaSessionAsync(
        string directoryName, string displayName, string? bio, byte[]? avatarPng)
    {
        var dir = Path.Combine(_rootDir, directoryName);
        Directory.CreateDirectory(dir);

        var options = new VaultStorageOptions { BaseDirectory = dir };
        var masterKey = MasterKeyHandle.GenerateRandom();

        // Mirror the Stage-1 unlock path: run schema migrations on a temporary
        // key-pinned context before the Stage-2 host opens the vault.
        var dbOptions = new DbContextOptionsBuilder<PercolatorDbContext>()
            .UseSqlite($"Data Source={options.DatabaseFilePath};Mode=ReadWriteCreate")
            .AddInterceptors(new SqlCipherPragmaInterceptor(masterKey, options))
            .Options;
        await using (var context = new PercolatorDbContext(dbOptions))
        {
            (await new SqliteDatabaseMigrator(context, NullLogger<SqliteDatabaseMigrator>.Instance)
                    .MigrateAsync(masterKey)
                    .ConfigureAwait(false))
                .IsSuccess.Should().BeTrue();
        }

        var factory = new DesktopStage2SessionFactory(_stage1, options);
        var session = factory.CreateSession(masterKey);
        _sessions.Add(session);

        var personaId = PublicIdentityId.New();
        await session.Services.GetRequiredService<IPersonaDirectory>()
            .CreateAsync(personaId, displayName, bio, avatarPng)
            .ConfigureAwait(false);

        return new TestSession(session, personaId);
    }

    /// <summary>
    /// Mirrors <see cref="WindowHandoffCoordinator.TransitionToMainShellAsync"/>: seeds the
    /// active identity set + persona projection BEFORE hosted workers start, then launches
    /// the Stage-2 background pipeline (drain, outbox dispatch, group stream).
    /// </summary>
    private static async Task ActivateSessionAsync(TestSession test, string displayName)
    {
        var sp = test.Session.Services;
        test.Session.Services.GetRequiredService<ICurrentPersonaService>()
            .InitializeActivePersonas(new[]
            {
                new ActivePersonaModel(test.PersonaId, displayName)
            });
        await sp.GetRequiredService<IActiveIdentitySet>()
            .AddAsync(test.PersonaId)
            .ConfigureAwait(false);

        await test.Session.StartAsync().ConfigureAwait(false);
    }

    /// <summary>Builds the invite URI exactly as the Share-Invitation dialog does.</summary>
    private static async Task<string> BuildInvitationUriAsync(
        TestSession host, ExchangeDirectoryEntry exchange)
    {
        var sp = host.Session.Services;
        var persona = host.PersonaId;

        using var scope = sp.CreateScope();
        var identityKey = await scope.ServiceProvider
            .GetRequiredService<ILocalIdentityKeyStore>()
            .GetIdentityPublicKeyAsync(persona)
            .ConfigureAwait(false);
        var relayEntry = (await scope.ServiceProvider
                .GetRequiredService<IRelayDirectory>()
                .ListAsync()
                .ConfigureAwait(false))
            .First(r => r.RelayIdentityId.Value == exchange.RelayIdentityId);

        var context = new FakeDialogContext<ShareInvitationDialogParams>(
            new ShareInvitationDialogParams(
                persona,
                identityKey,
                relayEntry.Endpoint,
                new[] { relayEntry.Endpoint },
                relayEntry.RelaySigningPublicKey is { } key
                    ? new Dictionary<RelayEndpoint, IdentityKey> { [relayEntry.Endpoint] = key }
                    : new Dictionary<RelayEndpoint, IdentityKey>()));

        var dialog = ActivatorUtilities.CreateInstance<ShareInvitationDialogViewModel>(
            scope.ServiceProvider, context);
        dialog.ErrorMessage.Should().BeNull();
        return dialog.InvitationUrl;
    }

    // ── Convergence helpers — event-driven, zero Task.Delay ────────────────────────────

    private static void Mark(string phase) =>
        TestContext.Progress.WriteLine($"[E2E {DateTime.UtcNow:HH:mm:ss.fff}] {phase}");

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    private static async Task WaitUntilAsync(
        Func<bool> condition, string description, Func<string>? diagnostics = null,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? ConvergeTimeout);
        // PeriodicTimer (Task.Delay/Thread.Sleep are banned by VM-010): paces the poll so a
        // tight Task.Yield spin cannot starve the shared testhost thread pool that also runs
        // both personas' Kestrel hosts, drain schedulers, and SQLCipher access.
        using var timer = new PeriodicTimer(PollInterval);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                var detail = diagnostics?.Invoke();
                Assert.Fail($"Timed out waiting for: {description}" +
                    (string.IsNullOrEmpty(detail) ? "" : $" | {detail}"));
            }

            await timer.WaitForNextTickAsync();
        }
    }

    private static async Task<TEvent> WaitForEventAsync<TEvent>(
        IEventSubscriber subscriber, Func<TEvent, bool> predicate, string description)
        where TEvent : IApplicationEvent
    {
        var tcs = new TaskCompletionSource<TEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = subscriber.Subscribe<TEvent>((e, _) =>
        {
            if (predicate(e))
            {
                tcs.TrySetResult(e);
            }

            return ValueTask.CompletedTask;
        });

        try
        {
            return await tcs.Task.WaitAsync(ConvergeTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"Timed out waiting for event: {description}");
            throw;
        }
    }

    private static ulong NowMs() =>
        (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static string DigitsOnly(string formatted) =>
        new(formatted.Where(char.IsDigit).ToArray());

    private sealed record TestSession(IAuthenticatedSession Session, PublicIdentityId PersonaId)
    {
        public T Get<T>() where T : notnull => Session.Services.GetRequiredService<T>();
    }

    private sealed class FakeDialogContext<TData> : IDialogContext<TData>
    {
        public FakeDialogContext(TData data) => Data = data;
        public TData Data { get; }
        public global::Percolator.Desktop.Common.Windowing.IWindowHandle? WindowHandle => null;
        public void Close() { }
        public void Cancel() { }
    }

    private sealed class FakeDialogContext<TData, TResult> : IDialogContext<TData, TResult>
    {
        public FakeDialogContext(TData data) => Data = data;
        public TData Data { get; }
        public TResult? Result { get; private set; }
        public global::Percolator.Desktop.Common.Windowing.IWindowHandle? WindowHandle => null;
        public void Close(TResult result) => Result = result;
        public void Cancel() { }
    }

    /// <summary>Minimal valid PNG encoder — deterministic test avatar bytes.</summary>
    private static byte[] CreateTestPng(int size)
    {
        var rng = new Random(42);
        var raw = new byte[size * (size * 3 + 1)];
        rng.NextBytes(raw);
        for (var y = 0; y < size; y++)
        {
            raw[y * (size * 3 + 1)] = 0; // filter byte per scanline
        }

        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            ds.Write(raw, 0, raw.Length);
        }

        var idat = ms.ToArray();
        var ihdr = new byte[13];
        BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(size)).CopyTo(ihdr, 0);
        BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(size)).CopyTo(ihdr, 4);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // color type RGB

        using var png = new MemoryStream();
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        WriteChunk(png, "IHDR", ihdr);
        WriteChunk(png, "IDAT", idat);
        WriteChunk(png, "IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        var lengthBytes = BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(data.Length));
        var crc = new byte[4];
        var crcValue = Crc32(typeBytes.Concat(data).ToArray());
        BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(unchecked((int)crcValue))).CopyTo(crc, 0);
        stream.Write(lengthBytes);
        stream.Write(typeBytes);
        stream.Write(data);
        stream.Write(crc);
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}

#endif
