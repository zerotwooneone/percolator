namespace Percolator.Desktop.Common.Session;

using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Application.Connections;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.DependencyInjection;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.FileTransfer.DependencyInjection;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Shell.ViewModels;
using Percolator.Desktop.Features.Startup.ViewModels;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Infrastructure.Persistence.Queries;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.PluginSdk;


/// <summary>
/// Session-container registrations owned by the Desktop executable (CTX-03). Session-bound
/// facades and ViewModels ctor-inject session ports directly; the Stage-1 singletons they
/// still depend on are forwarded as live instances, not re-registrations.
/// </summary>
internal static class DesktopSessionServiceCollectionExtensions
{
    public static IServiceCollection AddDesktopSessionServices(
        this IServiceCollection services,
        IServiceProvider stage1)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(stage1);

        // Session-bound Desktop services + VMs.
        services.AddTransient<IExchangeDirectory, ExchangeDirectoryService>();
        services.AddTransient<IPersonaDirectory, PersonaDirectoryService>();
        // Vault-backed launch settings — personas and relay hosts share the one encrypted
        // identity_settings table via IVaultSettingsStore (STOR-03).
        services.AddSingleton<IDesktopSettingsRepository, VaultDesktopSettingsRepository>();
        // WIN-02: shell geometry rides the same store — JSON in the vault's app_settings.
        services.AddSingleton<IShellWindowGeometryStore, VaultShellWindowGeometryStore>();
        // Single owner of the Gate.SelectedExchangeIds JSON contract + the auto-start
        // launch planner resolved at the window-handoff composition seam (F50/F51).
        services.AddSingleton<Features.Startup.Services.IExchangeLaunchSelectionStore,
            Features.Startup.Services.ExchangeLaunchSelectionStore>();
        services.AddTransient<Features.Startup.Services.IExchangeLaunchPlanner,
            Features.Startup.Services.ExchangeLaunchPlanner>();
        services.AddTransient<IdentityGateViewModel>();
        services.AddTransient<MainWindowViewModel>();     // resolved at the WIN-02 seam
        services.AddTransient<PersonaProfileDrawerViewModel>(); // IWindowManager.Show<> resolves via GetRequiredService
        // Dialog ViewModels (CreatePersonaDialogViewModel, DeletePersonaDialogViewModel, etc.)
        // are instantiated on-demand inside scoped dialog lifetimes via IWindowManager (ActivatorUtilities + IDialogContext).
        services.AddSingleton<IQrCodeGenerator, QrCodeGenerator>();
        services.AddSingleton<ICurrentPersonaService, CurrentPersonaService>();
        services.AddSingleton<Percolator.Apps.FileTransfer.Ports.INetworkEndpointDiscoveryPort>(_ =>
            new Percolator.Infrastructure.Plugins.FileTransfer.NetworkInterfaceEndpointDiscoveryPort(
                allowLoopback: true));

        // Navigation and Left Rail state services (DESK-05)
        services.AddSingleton<IShellNavigationStateService, ShellNavigationStateService>();
        services.AddSingleton<IRelayStateService, RelayStateService>();
        services.AddSingleton<IInboundRequestStateService, InboundRequestStateService>();
        services.AddTransient<TransportsSidebarViewModel>();

        // Outbound pending connection state services (CONN-08)
        services.AddSingleton<IPeerConnectionService, DesktopPeerConnectionService>();
        // Conversation state and query services (DESK-06) - thread-safe singleton over IDbContextFactory
        services.AddSingleton<IConversationListQueryService, SqlConversationListQueryService>();
        services.AddSingleton<IConversationStateService, ConversationStateService>();
        // Dismissed-transfer strip state (UI-REFINE): session-scoped so ids never bleed
        // across persona switches or linger after vault lock.
        services.AddSingleton<ITransferDismissalService, TransferDismissalService>();
        services.AddTransient<ChatsSidebarViewModel>();
        services.AddSingleton<Percolator.Desktop.Features.Transports.Services.IPendingRequestActionService,
            Percolator.Desktop.Features.Transports.Services.PendingRequestActionService>();
        services.AddTransient<Percolator.Desktop.Features.Transports.ViewModels.PendingRequestsPanelViewModel>();
        services.AddSingleton<Percolator.Desktop.Common.Services.IThemeService,
            Percolator.Desktop.Common.Services.AvaloniaThemeService>();
        services.AddTransient<Percolator.Desktop.Features.Transports.ViewModels.AccountPopoverViewModel>();

        // Real-time messaging, volatile drafts, and LRU session scope factory (DESK-07)
        services.AddSingleton<IChatDraftStateService, ChatDraftStateService>();
        services.AddSingleton<ISessionScopeFactory, SessionScopeFactory>();
        services.AddSingleton<IChatMessageQueryService, SqlChatMessageQueryService>();

        services.AddScoped<IOutboundConnectionWorkflow, OutboundConnectionWorkflow>();
        services.AddScoped<InboundConnectionWorkflow>();
        services.AddSingleton<IInboundConnectionWorkflow, DesktopInboundConnectionWorkflow>();
        services.AddScoped<Percolator.Application.Identities.IPersonaProvisioningService, Percolator.Application.Identities.PersonaProvisioningService>();
        services.AddScoped<Percolator.Application.Delivery.IRelayLinkWorkflow, Percolator.Application.Delivery.RelayLinkWorkflow>();
        services.AddScoped<Percolator.Application.Delivery.IRelayEndpointScanWorkflow, Percolator.Application.Delivery.RelayEndpointScanWorkflow>();

        // Inbound contact query service (CONN-11) - thread-safe singleton over IDbContextFactory
        services.AddSingleton<IPeerContactQueryService, SqlPeerContactQueryService>();

        // Inspector drawer surface (DESK-12): mute presets persist via the vault
        // settings store; the action facade resolves scoped workflows per call.
        services.AddSingleton<IConversationMuteStateService, ConversationMuteStateService>();
        services.AddSingleton<IConversationPinStateService, ConversationPinStateService>();
        services.AddSingleton<Percolator.Desktop.Features.Inspector.Services.IInspectorActionService,
            Percolator.Desktop.Features.Inspector.Services.DesktopInspectorActionService>();
        services.AddTransient<Percolator.Desktop.Features.Inspector.ViewModels.ProfileInspectorViewModel>();

        // DESK-14: quick-switcher share-invite launcher — scoped vault ports resolved
        // per call via IServiceScopeFactory.
        services.AddSingleton<Percolator.Desktop.Features.Shell.Services.IShareInvitationLauncher,
            Percolator.Desktop.Features.Shell.Services.ShareInvitationLauncher>();

        // DESK-15: chat-surface facades — scoped application ports resolved per call so
        // ViewModels hold no repository, store, or service-provider references ([VM-003]).
        services.AddSingleton<Percolator.Desktop.Features.Chats.Services.IIntroductionQueryService,
            Percolator.Desktop.Features.Chats.Services.IntroductionQueryService>();
        services.AddSingleton<Percolator.Desktop.Features.Chats.Services.IPeerProfileActionService,
            Percolator.Desktop.Features.Chats.Services.PeerProfileActionService>();

        // F4: searchable emoji/Nerd-glyph catalog + host-agnostic picker VM
        // (quick-react and composer-insert surfaces share the same VM).
        services.AddSingleton<Percolator.Desktop.Features.Chats.Services.IEmojiCatalogService,
            Percolator.Desktop.Features.Chats.Services.EmojiCatalogService>();
        services.AddTransient<Percolator.Desktop.Features.Chats.ViewModels.EmojiPickerViewModel>();
        services.AddTransient<Func<Percolator.Desktop.Features.Chats.ViewModels.EmojiPickerViewModel>>(
            sp => () => sp.GetRequiredService<Percolator.Desktop.Features.Chats.ViewModels.EmojiPickerViewModel>());

        // Wave-3: per-channel composer factory — the only IServiceProvider seam;
        // resolved inside the channel scope so scoped deps share channel lifetime.
        services.AddScoped<Percolator.Desktop.Features.Chats.Services.IChatComposerViewModelFactory,
            Percolator.Desktop.Features.Chats.Services.ChatComposerViewModelFactory>();

        // DESK-14: mute-aware notification fanout — subscribes ChannelPayloadAppendedEvent
        // with the strict inbound-silence gate.
        services.AddHostedService<DesktopNotificationCoordinator>();

        // Persona relay query service (CONN-12d) - thread-safe singleton over IDbContextFactory
        services.AddSingleton<IPersonaRelayQueryService, SqlPersonaRelayQueryService>();

        // Peer profile query + singleton avatar cache (DESK-09) — metadata reads are a
        // singleton over IDbContextFactory-backed repositories; avatar/blob reads stay
        // scoped (IBlobStorageService is Scoped). The cache resolves the scoped avatar
        // service per call via IServiceScopeFactory.
        services.AddSingleton<IPeerProfileQueryService, Percolator.Application.Profiles.PeerProfileQueryService>();
        services.AddScoped<IPeerAvatarQueryService, Percolator.Application.Profiles.PeerAvatarQueryService>();
        services.AddSingleton<IPersonaAvatarCache, PersonaAvatarCache>();

        // Group avatar cache ([UISS-011]): hash-keyed singleton feeding
        // ConversationStateService's canonical AvatarBytes enrichment; resolves the
        // scoped profile/serializer/blob services per call via IServiceScopeFactory.
        services.AddSingleton<IGroupAvatarCache, GroupAvatarCache>();

        // App-payload dispatch surface for the mailbox drain (DRAIN-06): without these,
        // the shared IAppRouter registers no handlers and drained payloads die as
        // unhandled terminal rejections.
        services.AddChatApp();
        services.AddFileTransferApp(enableIngressByDefault: true);

        // Session-bound window manager: window scopes come off the SESSION root — no
        // provider parameter on Show/ShowDialogAsync and zero call-site changes (the
        // Stage-1 singleton keeps its own instance untouched).
        services.AddSingleton<IWindowManager>(sp =>
            new WindowManager(sp, sp.GetRequiredService<ILogger<WindowManager>>()));

        // Stage-1 live-instance imports — the Stage-1 deps session-bound VMs
        // ctor-inject. ILogger<> resolves free via Host.CreateDefaultBuilder;
        // ICryptoEngine/IDateTimeProvider come from the session's own core-slice
        // registrations.
        services.AddSingleton(_ => stage1.GetRequiredService<IWindowHandoffCoordinator>());
        services.AddSingleton(_ => stage1.GetRequiredService<IIdenticonGenerator>());
        services.AddSingleton(_ => stage1.GetRequiredService<Percolator.Application.Ports.IPortReservationService>());
        services.AddSingleton(_ => stage1.GetRequiredService<IClipboardService>());
        services.AddSingleton(_ => stage1.GetRequiredService<IToastService>());
        services.AddSingleton(_ => stage1.GetRequiredService<ILauncherService>());
        services.AddSingleton(_ => stage1.GetRequiredService<IDialogService>());
        services.AddSingleton(_ => stage1.GetRequiredService<IFilePickerService>());
        services.AddSingleton(_ => stage1.GetRequiredService<IImageDownscalerService>());
        services.AddSingleton(_ => stage1.GetRequiredService<IPlatformNotificationBridge>());
        services.AddSingleton(_ => stage1.GetRequiredService<TimeProvider>());

        return services;
    }
}
