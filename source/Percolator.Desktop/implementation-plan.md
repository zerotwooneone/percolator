# Percolator.Desktop Implementation Plan

---

## 1. Executive Summary & Core Architectural Invariants

`Percolator.Desktop` is the cross-platform desktop UI for the Percolator ecosystem, targeting **Windows, Linux, and macOS** using **Avalonia UI 11.2**, **FluentAvalonia 2.1**, **CommunityToolkit.Mvvm 8.4**, **R3 1.3.1**, **R3Extensions.Avalonia 1.3.1**, and **ObservableCollections.R3 3.3.4** on **.NET 10**.

### 1.1 Architectural & Security Invariants

1. **Two-Stage Container Architecture & Zero-Repository Pre-Unlock Gate (`DEP-DESKTOP-TWO-STAGE-CONTAINER-LIFECYCLE`, `DEP-DESKTOP-STARTUP-VAULT-AUTHENTICATION`, `INV-DESKTOP-TWO-STAGE-HANDOFF`)**:
   * **Unified Encrypted SQLite (`percolator.db`)**: All application data resides in a single database encrypted with SQLCipher AES-256-CBC with WAL mode (`DEC-SQLITE-WAL-PRAGMAS`).
   * **Bootstrap Container (Root DI)**: On startup, `App.axaml.cs` builds a lightweight container hosting only core presentation and bootstrap infrastructure (`IWindowManager`, `IWindowHandoffCoordinator`, `ICryptoEngine`, `IDateTimeProvider`, and `IDatabaseUnlockCoordinator`). **Zero SQLite DbContexts, repositories, or background sync workers exist in memory prior to unlock.**
   * **Unified Startup Frame ($480 \times 600\text{ px}$)**:
     * Screen 1 (Vault Setup / Unlock) and Screen 2 (Identity & Exchange Gate) share a single centered window frame to eliminate screen flashing or awkward window resizing during startup.
     * *First-Time Setup (`DatabaseSetupStatus.Uninitialized`)*: Guides the user to create a master password and optional emergency duress passphrase. An empty master password (`""`) triggers an explicit confirmation dialog before vault initialization.
     * *Subsequent Launches (`DatabaseSetupStatus.Locked`)*: Presents the passphrase field requiring explicit unlock.
     * *Duress Kill Switch & Decoy Transition (`DEC-TWIN-SLOT-DURESS-HEADER`)*: Entering an established duress passphrase cryptographically shreds the real vault key and header in $< 2\text{ ms}$, creates a valid decoy database encrypted with the duress key, and transitions seamlessly into Screen 2 (State 2B: Empty Vault) with zero error popups, alert badges, or forensic crash indicators.
   * **Canary Verification & Post-Unlock Schema Initialization (`DEC-CANARY-ERROR26-UNWRAP`)**:
     * Derives a 256-bit candidate key using Argon2id ($m=64\text{ MB}$, $t=3\text{ iterations}$, $p=4\text{ lanes}$, `DEC-ARGON2ID-PARAMETERS`) and evaluates AEAD slots.
     * Validates passphrase with an isolated canary query `SELECT count(*) FROM sqlite_master;`, explicitly trapping native error code `26` (`SQLITE_NOTADB`).
     * On success, `IDatabaseMigrator` applies the current EF Core model DDL cleanly via `GenerateCreateScript()`. During active pre-production development, **no EF Core migrations or ad-hoc `ALTER TABLE` upgrade scripts are used**—modify entities and `PercolatorDbContext.OnModelCreating` directly and delete local `.db` files when schema changes.
   * **Authenticated Host (`IHost`)**:
     * Instantiates an executable-composed child `IHost` (`DesktopStage2SessionFactory` per `DEC-EXECUTABLE-SESSION-COMPOSITION`) containing `PercolatorDbContext`, connection pools with native `SQLitePCL.raw.sqlite3_key` interceptor (`DEC-PINNED-SQLITE-KEY`), domain repositories, query services, and background workers, enforcing `ValidateScopes` and `ValidateOnBuild`.
     * `await session.StartAsync()` automatically discovers and launches all registered `IHostedService` instances.
   * **Window Handoff & Relocking (`DEP-DESKTOP-SESSION-LOCK-ZEROIZATION`)**:
     * On persona/exchange launch confirmation, `StartupWindow` closes and `MainWindow` ($1200 \times 800\text{ px}$) opens, restoring saved window geometry via `IShellWindowGeometryStore`.
     * Session lock or app exit shows `StartupWindow` first, closes `MainWindow` (persisting geometry while the Stage-2 container is still live), triggers `session.StopAsync()`, flushes connection pools via `SqliteConnection.ClearAllPools()`, zeroizes the key buffer via `CryptographicOperations.ZeroMemory`, disposes the authenticated `IHost`, and leaves `StartupWindow` in Screen 1B unlock state.
2. **Total Network Stealth Startup Invariant (`DEP-DESKTOP-PRE-ACTIVATION-STEALTH`, `INV-DESKTOP-STEALTH-ACTIVATION-GATE`)**:
   * On launch, the application operates in **total network stealth**—zero sockets bound and zero Kestrel/gRPC listeners or relay drain streams active.
   * Personas never bind chat listener ports; local sockets bind **only** when a user explicitly selects a **Self-Hosted Exchange** for launch in Screen 2 (`IdentityGateView`), and outbound relay connections begin only after explicit persona launch.
   * Session lock immediately terminates all self-hosted exchange listeners and active relay connections, returning the application to stealth mode.
3. **Inbound Connection Silence Invariant (`DEP-DESKTOP-UNSOLICITED-CONSENT-GATE`, `DEC-PULL-BASED-CONSENT-STAGING`, `DEP-DESKTOP-PEER-BLOCK-UI-SILENCE`)**:
   * Inbound unsolicited 1:1 handshakes and Group V2 invitations **must never** interrupt the user with OS toasts, audio pings, or popup modals.
   * Inbound requests illuminate a subtle indicator badge on the `[Pending Requests]` button anchored at the bottom of the Left Sidebar (above the active persona avatar); user review is strictly pull-based.
4. **Domain Purity & Presentation Model Isolation (`DEP-DESKTOP-SEGREGATION-ROLE`, `INV-DESKTOP-PRESENTATION-MODELS`)**:
   * `Percolator.Domain` is strictly isolated from UI dependencies (zero UI interfaces, zero dispatcher calls, zero snapshotting methods on domain entities).
   * All reactive UI models live exclusively in `Percolator.Desktop.Features.*.Models`.
   * Presentation models implement `.ToSnapshot()` returning immutable C# `record` types for lock-free background reads, caching, and export.
5. **State Ownership Boundary (`INV-DESKTOP-STATEFUL-PROJECTIONS`, `INV-DESKTOP-THREAD-DISCIPLINE`)**:
   * **Local State (Owned by ViewModels)**: Transient view state (input text, validation errors, accordion expansion, dialog visibility, scroll offsets) is private to the ViewModel.
   * **Shared State (Owned by Stateful UI Services)**: Cross-cutting presentation state (active personas, linked relays, quarantined 1:1 & group consent queue, conversation directory, and volatile drafts) is owned exclusively by session-scoped **Stateful UI Services** (`CurrentPersonaService`, `RelayStateService`, `InboundRequestStateService`, `ConversationStateService`, `ShellNavigationStateService`, `ChatDraftStateService`).
   * Stateful UI Services are **100% UI-agnostic**—they operate on background worker threads, guard mutations with concurrency gates (`lock` / `SemaphoreSlim`), and expose canonical read-only synchronized views (`ISynchronizedView<TSource, TView>`) or `IReadOnlyList<T>` (`[UISS-002]`, `[UISS-005]`).
6. **Volatile Draft & LRU ViewModel Caching (`DEP-DESKTOP-VOLATILE-DRAFT-ISOLATION`, `DEC-LRU-SESSION-SCOPES`, `DEC-DEBOUNCED-DROP-RELOAD`)**:
   * The desktop application maintains an in-memory `ChatDraftStateService` and an LRU cache of recently active `ChatViewModel` child DI scopes (`SessionScopeFactory`, capacity 3–5).
   * Switching between chats or personas restores unsent message drafts, scroll positions, and composer state from volatile memory without database re-fetching or schema pollution.
7. **Strict R3 Reactive Programming Rules (`R3-001` through `R3-014`)**:
   * **Avalonia Dispatcher Integration (`R3-001`)**: Configured in `Program.cs` via `.UseR3()`, wiring `AvaloniaDispatcherTimeProvider` and `AvaloniaDispatcherFrameProvider` into `ObservableSystem`.
   * **Filter Early, Marshal Late (`R3-002`, `R3-011`)**: Perform filtering, deduplication, debounce, and sorting on background worker threads; only marshal to the UI thread at the terminal step via `.ObserveOnCurrentSynchronizationContext()` or `.ObserveOnUIThread()`.
   * **Throttle the Firehose (`R3-007`)**: High-frequency streaming events must be sampled (`.Sample(TimeSpan.FromMilliseconds(16), _timeProvider)`) to protect the UI thread from 60fps+ inundation.
8. **CQRS Read Model Boundary & Domain Repository Prohibition (`[VM-006]`, `anti-shortcut-discipline` Rule 6)**:
   * **Strict CQRS Read Rule**: UI State Services and ViewModels MUST NEVER inject write-side domain aggregate repositories (`*Repository`) to load data for UI display.
   * **Mandatory Query Services**: All UI list populations and read projections MUST consume dedicated CQRS Query Services (`*QueryService`: `IPersonaRelayQueryService`, `IPeerContactQueryService`, `IGroupInvitationQueryService`, `IConversationListQueryService`, `IChatMessageQueryService`, `IPeerProfileQueryService`) returning flat, immutable read models (`*ReadModel`). Domain repositories are reserved strictly for transactional write operations inside application workflows.
9. **Zero-Tolerance Anti-Shortcut Disciplines (`[VM-003]`, `[VM-018]`, `[VM-019]`, `[UISS-002]`, `[UISS-005]`, `[UISS-006]`)**:
   * **Mandatory Constructor DI (`[VM-003]`)**: All required dependencies must be non-nullable constructor parameters validated with `ArgumentNullException.ThrowIfNull(dep)`. Nullable defaults (`dep = null`) or default mock fallbacks to take shortcuts in tests are strictly prohibited.
   * **Prohibition Against Synthetic In-Memory Databases (`anti-shortcut-discipline` Rule 2)**: Storing mutable dictionaries of all messages or contacts in RAM as a duplicate database is strictly prohibited. Historical data resides in encrypted SQLite; UI State Services manage only shared *transient* presentation state.
   * **Ban `GlobalUsings.cs` Catch-All Shims**: Adding `global using` directives (`GlobalUsings.cs`) to mask missing `using` statements after moving/renaming types is strictly prohibited.
   * **Safe Collection Event Dispatching (`[VM-019]`)**: When calling `view.ToNotifyCollectionChanged(...)`, conditionally pass `SynchronizationContextCollectionEventDispatcher.Current` only if `SynchronizationContext.Current != null`. Unconditional access throws `TypeInitializationException` in unit tests.
   * **Compiled Bindings Contract (`[VM-018]`)**: All Views and `DataTemplate` roots must specify explicit `x:DataType` to prevent runtime reflection fallback.

---

## 2. Technology Stack & Component Architecture

| Component | Library / Framework | Architectural Purpose |
| :--- | :--- | :--- |
| **UI Framework** | Avalonia UI 11.2 | Cross-platform XAML rendering engine for Windows, Linux, and macOS |
| **Control System** | FluentAvalonia 2.1 | Fluent v2 WinUI styling, `FluentAvaloniaTheme`, dynamic palettes, `ContentDialog` |
| **Session Lifecycle** | `DesktopStage2SessionFactory` & `IWindowHandoffCoordinator` | Executable-composed Stage-2 `IHost`, startup-to-shell window swap, geometry persistence, and secure relock |
| **Privacy & Security** | `INetworkStealthGate` | Gated listener activation ensuring zero open sockets until self-hosted exchange confirmation |
| **Port Leasing** | `IPortReservationService` | Dynamic port availability probing, conflict detection, and leasing for self-hosted exchanges |
| **Draft Caching** | `IChatDraftStateService` | Volatile in-memory draft, scroll offset, and attachment caching |
| **Iconography** | Segoe Fluent Icons + FiraCode Nerd Font | Fluent icons for UI controls; embedded Nerd Font for network & relay glyphs |
| **Custom UI Primitives** | `PeerAvatar`, `StatusChip`, `Badge` | Reusable controls for profile pictures/identicons, status pills, and notification badges |
| **Session Scoping** | `SessionScopeFactory` | LRU-cached child DI scopes for active conversation ViewModels (`DEC-LRU-SESSION-SCOPES`) |
| **Data Synchronization** | `ChatReloadCoordinator` | Debounced reactive query batching with `AwaitOperation.Drop` (`DEC-DEBOUNCED-DROP-RELOAD`) |
| **MVVM Tooling** | CommunityToolkit.Mvvm 8.4 | Source-generated `[ObservableProperty]`, `[RelayCommand]` |
| **Reactive Pipelines** | R3 (v1.3.1) + R3Extensions.Avalonia | Reactive pipelines and Avalonia Dispatcher providers |
| **Collection Sync** | ObservableCollections.R3 (v3.3.4) | Synchronized collection projections and free-threaded `ObservableList<T>` |
| **Hosting & DI** | `Microsoft.Extensions.Hosting` | Two-stage dependency injection (`BootstrapContainer` vs. `AuthenticatedSession`) |
| **Domain & App Core** | `Percolator.Domain`, `Percolator.Application`, `Percolator.Apps.Chat` | Relay-only Sealed Sender messaging, PQXDH/Double Ratchet, Group V2 SenderKey, profiles, and invitations |

---

## 3. UI Directory Structure & Layout

```
Percolator.Desktop/
├── Assets/
│   └── Fonts/
│       └── FiraCodeNerdFontMono-Regular.ttf
├── Common/
│   ├── Behaviors/                        # Badge.cs, SidebarDragDropBehavior.cs ([DESK-13])
│   ├── Controls/                         # NerdGlyph.cs, NerdIcon.cs, NerdIconSource.cs, PeerAvatar, StatusChip
│   ├── Converters/                       # IdentityHashToBrushConverter, PngBytesToBitmapConverter ([DESK-09])
│   ├── EventBusExtensions.cs             # ObserveEvent<T> / ObserveEventOnUIThread<T>
│   ├── Navigation/                       # IShellNavigationStateService.cs, LeftRailTarget.cs, ShellNavigationStateService.cs
│   ├── Services/                         # CurrentPersonaService, PersonaDirectoryService, ExchangeDirectoryService, NetworkStealthGate, QrCodeGenerator, IdenticonGenerator, PlatformNotificationBridge ([DESK-14])
│   ├── Session/                          # DesktopStage2SessionFactory.cs, DesktopSessionServiceCollectionExtensions.cs
│   ├── Storage/                          # IDesktopSettingsRepository.cs, VaultDesktopSettingsRepository.cs
│   ├── Styles/                           # Spacing.axaml, CustomStyles.axaml
│   └── Windowing/                        # IWindowManager.cs, WindowManager.cs, IWindowHandoffCoordinator.cs, WindowHandoffCoordinator.cs, VaultShellWindowGeometryStore.cs
├── Features/
│   ├── Startup/                          # Screen 1 (Vault Gate) & Screen 2 (Identity & Exchange Gate, 480x600)
│   │   ├── Models/                       # StartupStateModel, SelectablePersonaModel, ExchangeModels, PersonaEditorInput/Result, AvatarPresentation
│   │   ├── ViewModels/                   # StartupHostViewModel, VaultSetupViewModel, VaultUnlockViewModel, IdentityGateViewModel, CreatePersonaDialogViewModel, DeletePersonaDialogViewModel, ExchangeCreationViewModel, ExchangeManageViewModel
│   │   └── Views/                        # StartupWindow, VaultSetupView, VaultUnlockView, IdentityGateView, CreatePersonaDialog, DeletePersonaDialog, ExchangeCreationWindow, ExchangeManageWindow, StopUsingExchangeDialogWindow
│   ├── Shell/                            # Screen 3 Main Shell Frame (1200x800)
│   │   ├── Models/                       # ActivePersonaModel.cs, QuickSwitcherItemModel.cs ([DESK-14])
│   │   ├── ViewModels/                   # MainWindowViewModel.cs, QuickSwitcherViewModel.cs ([DESK-14]), PersonaProfileDrawerViewModel.cs ([DESK-09])
│   │   └── Views/                        # MainWindow.axaml, QuickSwitcherDialog.axaml ([DESK-14]), PersonaProfileDrawerView.axaml ([DESK-09])
│   ├── Transports/                       # Screen 3 Left Rail (Relays/Folders, Add Connection, Global Pending Requests, Identity Footer)
│   │   ├── Models/                       # RelayChannelModel, RelayFolderModel ([DESK-13]), InboundPendingRequestModel, PendingGroupInviteModel ([DESK-10]), AddConnectionDialogModels, ShareInvitationDialogParams
│   │   ├── Services/                     # RelayStateService, InboundRequestStateService, DesktopInboundConnectionWorkflow, DesktopPeerConnectionService
│   │   ├── ViewModels/                   # TransportsSidebarViewModel, PendingRequestsPanelViewModel, AddConnectionDialogViewModel, ShareInvitationDialogViewModel
│   │   └── Views/                        # TransportsSidebarView, PendingRequestsPanelView, PendingRequestsPanelWindow, AddConnectionDialog, ShareInvitationDialog
│   ├── Chats/                            # Screen 3 Right Sidebar (Per-Relay Pinned Direct Messages & Groups) & Messaging View
│   │   ├── Controls/                     # ChatComposer.axaml, ReactionPickerFlyout.axaml
│   │   ├── Models/                       # ConversationSummaryModel, ChatMessageModel, ChatMessageSnapshot, ChatDraftModel, GroupCreationModels
│   │   ├── Services/                     # ConversationStateService, ChatDraftStateService, ChatReloadCoordinator, SessionScopeFactory
│   │   ├── ViewModels/                   # ChatsSidebarViewModel, ChatViewModel, ChatMessageViewModel, GroupCreationDialogViewModel
│   │   └── Views/                        # ChatsSidebarView.axaml, ChatView.axaml, GroupCreationDialog.axaml
│   └── Inspector/                        # Screen 3 Right-Anchored Inspector Drawer ([DESK-12])
│       ├── Models/                       # DirectPeerInspectorModel.cs, GroupInspectorModel.cs, RelayInspectorModel.cs
│       ├── ViewModels/                   # ProfileInspectorViewModel.cs
│       └── Views/                        # ProfileInspectorView.axaml
├── ViewModels/
│   └── ViewModelBase.cs                  # ObservableObject + DisposableBag base class
├── App.axaml
├── App.axaml.cs
├── Program.cs
└── Percolator.Desktop.csproj
```

---

## 4. Sequential Implementation Tickets (Simulator Parity Roadmap)

```mermaid
flowchart TD
    F["Completed Foundation: [DESK-01]-[DESK-07-C] (Vault Gate, Stage-2 DI, Shell Frame, Relay-Only Protocol)"]
    D8["[DESK-08] Protocol Drift Cleanup & Relay Bootstrap Parity (Local/Remote Exchanges + Key/Profile Publishing)"]
    D9["[DESK-09] Own Profile Editing, Multi-Persona Switcher & Peer Avatar Retrieval/Display"]
    D10["[DESK-10] 1:1 & Group V2 Request Lifecycle Parity (Create, Invite, Accept, Reject, Block & Chat)"]
    D11["[DESK-11] Entity Deletion & Teardown Workflows (Delete Persona, Delete Peer, Remove/Delete Relay)"]
    D12["[DESK-12] Right-Anchored Profile, Group & Relay Inspector Drawer (Signal-Parity Key Verification)"]
    D13["[DESK-13] Relay Folders & Sidebar Drag-and-Drop Reordering"]
    D14["[DESK-14] Desktop System Integration, Native Notifications & Quick-Switcher (Ctrl+K)"]
    D15["[DESK-15] Headless UI, Architecture Guardrails & Simulator-Parity Verification Suite"]

    F --> D8 --> D9 --> D10 --> D11 --> D12 --> D13 --> D14 --> D15
```

### Completed Foundation (`[DESK-01]` – `[DESK-07-C]`)

- **`[DESK-01]` through `[DESK-07-C]`** (vault setup/unlock/duress, Screen 2 persona & self-hosted exchange tiles, executable-owned Stage-2 DI & window geometry persistence, left rail, conversation directory, chat transcript/drafts, CQRS read models, 1:1 inbound consent queue, and v3 relay-pinned invitation URIs) are completed in git history.
- **Current Transport & Protocol Baseline**: All chat, handshake, and profile traffic uses **Relay-Only Transport** with canonical `RelayIdentityId = DeriveRelayIdentityId(RelaySigningPublicKey)`, relay-scoped `ChannelId.DeterministicForDirect(a, b, relayIdentityId)`, **Signal-parity Sealed Sender v1/v2 MRM, PQXDH + multi-chain `DirectRatchetSessionRecord`, `GroupSendEndorsement` Group V2 epochs, and channel-level disappearing timers**.
- Treat [`Percolator.Desktop/spec/Design.md`](spec/Design.md) and [`Percolator.Desktop/shell-flow.md`](shell-flow.md) as the authoritative architectural and UX references.

---

### [DESK-08] Protocol Drift Cleanup & Relay Bootstrap Parity (Local/Remote Exchanges + Key/Profile Publishing)
* **Goal**: Eliminate leftover direct-P2P artifacts in Desktop and bring local/remote Exchange bootstrapping to parity with `Percolator.Simulator` so linking or launching a Persona + Exchange reliably provisions mailboxes, publishes PQXDH pre-key bundles, and publishes initial profiles.
* **QMS Traceability**: `DEP-DESKTOP-PRE-ACTIVATION-STEALTH`, `HAZ-CROSS-RELAY-IDENTITY-CORRELATION`
* **Governing Specs**: `[VM-003]`, `[VM-006]`, `[VM-018]`, `[UISS-001]`, `[UISS-005]`
* **Scope & Deliverables**:
  1. **Canonical Relay Link & Launch Bootstrap (`IRelayLinkWorkflow` + `IPreKeyMaintenanceService`)**:
     * Wire shared `IRelayLinkWorkflow` (gRPC `GetRelayIdentity` PoP probe or pinned key verification, `LinkIdentityAsync`, `EnsureMailboxProvisionedAsync`, and initial `PublishPreKeyBundleAsync` with 20 classical + 20 PQ one-time pre-keys) and initial `IProfileSyncWorkflow.PublishOwnProfileAsync(advanceRevision: false)` across **both**:
       * **Screen 2 Launch** (`IdentityGateViewModel.LaunchPersonasAsync` / `ExchangeDirectoryService`): after `StartSelfHostedEndpointAsync` binds self-hosted exchanges and `ProvisionLinkedMailboxesAsync` runs, ensure every launched persona publishes/replenishes its pre-key bundle (`IPreKeyMaintenanceService`) and initial profile to its linked exchanges.
       * **In-Shell Remote Relay Linking** (`AddConnectionDialogViewModel`, `TransportsSidebarViewModel.OpenAddConnectionAsync`, `RelayStateService`): remove the `SeedPreKeysToRelay` opt-in toggle (pre-key & profile publication on link is mandatory for protocol reachability) and eliminate the duplicate `RegisterRemoteRelayAsync`/`LinkIdentityAsync` call path between `AddConnectionDialogViewModel` and `RelayStateService.AddRelayAsync`.
     * Remove nullable optional DI parameters (`ILocalIdentityKeyStore? = null`, `IRelayDirectory? = null`) from `TransportsSidebarViewModel` per `[VM-003]`.
  2. **Cross-Relay Identity Correlation Warning (`HAZ-CROSS-RELAY-IDENTITY-CORRELATION`)**:
     * When linking an existing `PublicIdentityId` that is already linked to at least one other Exchange (in `AddConnectionDialogViewModel` or `ExchangeManageViewModel`), present an explicit confirmation prompt warning that linking the same persona across multiple Exchanges allows those Exchanges or contacts across them to correlate the `PublicIdentityId`.
  3. **Delete Dead `OutboundPendingRetryWorker` & Update Pending-Acceptance Copy**:
     * Delete `Features/Transports/Services/IOutboundPendingRetryWorker.cs`, `OutboundPendingRetryWorker.cs`, and `FakeOutboundPendingRetryWorker.cs`.
     * Remove `IOutboundPendingRetryWorker` from `DesktopSessionServiceCollectionExtensions` and `ConversationStateService`.
     * Update outbound-pending UI strings in `ConversationStateService` and `ChatView.axaml` from *"Waiting for peer to come online..."* to *"Waiting for peer to accept connection request."*
  4. **Delete Dead Port-Range & Per-Persona Port-Leasing Code**:
     * Delete `Features/Transports/Models/PortRangePrivacyPreset.cs` and remove `SelectedPrivacyPreset`, `CustomRangeMin`, `CustomRangeMax`, `IsDefaultRangePreset`, `IsCustomRangePreset`, `IsSinglePortPreset`, `BoundPort`, and the unused `PortRange? portRange` local computation from `ShareInvitationDialogViewModel.cs`, `ShareInvitationDialog.axaml`, and `ShareInvitationDialogParams.cs` (retaining the linked-Exchange selector, v3 URI, and QR code).
     * Remove dead per-persona TCP port probing, port override popovers, and port lease acquisition from `IdentityGateViewModel`, `CreatePersonaDialogViewModel`, and `PersonaLaunchDescriptor` (only Self-Hosted Exchanges probe and lease listening ports).
  5. **Relays-Only Left Rail & Per-Relay Pinned `Direct Messages` / `Groups` Sidebar (`shell-flow.md` §§1–2)**:
     * Remove the obsolete top `[Direct Messages]` button and `LeftRailTarget.DirectMessagesTarget` from `LeftRailTarget.cs`, `ShellNavigationStateService.cs`, `TransportsSidebarViewModel.cs`, and `TransportsSidebarView.axaml`. The Left Rail exclusively selects a linked Relay (`RelayTarget(PublicIdentityId RelayIdentityId)`, or `None` when zero Relays are linked, auto-selecting the first/last-active linked Relay on persona load) above global `+`, `[Pending Requests]`, and the Identity footer.
     * Update `RelayStateService` / `ConversationStateService` so each `RelayChannelModel.UnreadCount` reflects the sum of unread 1:1 and Group V2 messages on that `RelayIdentityId`.
     * Update `ConversationSummaryModel` to carry `ConversationChannelKind Kind` (`Direct` vs. `Group`), delete the obsolete `ConversationRouteType.DirectP2P` filter, and partition `ChatsSidebarViewModel` / `ChatsSidebarView.axaml` for the selected `RelayIdentityId` into two collapsible sections:
       1. **`Direct Messages` (pinned at top)**: All 1:1 `DirectChannel`s (including outbound `PendingAcceptance`) on the selected Relay, with an inline `+` button to connect or share an invitation on that Relay.
       2. **`Groups` (below)**: All Group V2 conversations on the selected Relay, with an inline `+` button opening `GroupCreationDialogViewModel` pre-scoped to that Relay.
     * Render clear zero-relay and empty-relay onboarding states in `ChatsSidebarView.axaml`, and fix `ChatViewModel` initial `_expiringTimerLabel` default from `"Off"` to `"4 weeks"` (`28 days` per `DEC-DESKTOP-DISAPPEARING-TIMER-DEFAULT`).
* **Verification Gate**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`
  * Launching a Persona linked to a Self-Hosted Exchange publishes pre-keys and initial profile; generating an invite link and connecting from a second persona (or `Percolator.Simulator`) succeeds without `NOT_FOUND` pre-key errors; selecting a Relay displays its pinned `Direct Messages` section above `Groups` with accurate aggregate unread badges.

---

### [DESK-09] Own Profile Editing, Multi-Persona Switcher & Peer Avatar Retrieval/Display
* **Goal**: Enable full profile exchange (display name, status/bio, and custom PNG avatar blobs with identicon fallback), post-launch editing of the local persona's profile visible to peers, and switching between multiple active personas in the shell.
* **QMS Traceability**: `DEP-DESKTOP-PRESENTATION-MODEL-ISOLATION`, `HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`
* **Governing Specs**: `[VIEW-001]`, `[VM-003]`, `[VM-006]`, `[VM-018]`, `[UISS-002]`, `[R3-002]`
* **Scope & Deliverables**:
  1. **Peer & Local Avatar Retrieval + Decode Caching**:
     * Ensure `IPeerProfileQueryService` (`PeerProfileQueryService`) is registered in `DesktopSessionServiceCollectionExtensions` and exposes bounded byte retrieval (`GetAvatarAsync` over encrypted `IBlobStorageService` + inline source snapshot fallback, capped at $512\text{ KiB}$ with proper stream disposal).
     * Enforce `TrustedEndpointValidator` (`HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`): never auto-fetch a profile or avatar blob from an unlinked external Exchange without explicit user consent (`RequiresUserConsent`).
     * Add `Common/Converters/PngBytesToBitmapConverter.cs` (using `ConditionalWeakTable<byte[], Bitmap>` so immutable PNG byte arrays decode once across bindings) and a session-scoped revision-keyed avatar byte cache (caching only non-null bytes or confirmed avatar-less revisions so transient fetch races never pin a missing avatar).
     * Render real profile avatars (falling back to deterministic identicons via `PeerAvatar`) across:
       * `TransportsSidebarView` (bottom active persona avatar + identity switcher items),
       * `ChatsSidebarView` (1:1 peer avatars and group identicons),
       * `PendingRequestsPanelView` (inbound requester avatars), and
       * `ChatView` (conversation header and message author avatars).
  2. **Own Profile Editing (Pre-Launch & In-Shell Identity Drawer)**:
     * Extend `CreatePersonaDialogViewModel` / `CreatePersonaDialog.axaml` and create `Features/Shell/ViewModels/PersonaProfileDrawerViewModel.cs` + `PersonaProfileDrawerView.axaml` (triggered by clicking the bottom-left persona avatar in `TransportsSidebarView`):
       * Allow viewing/editing **Display Name**, **Status / Bio**, and **Custom Avatar Image** (via `IFilePickerService` image picker with PNG normalization/size validation, plus *"Reset to Identicon"*).
       * Include direct access to *"Share My Invitation"* (`ShareInvitationDialogViewModel`).
       * Persist and publish updates through `IProfileSyncWorkflow.PublishOwnProfileAsync(AdvanceRevision: true)` followed by `BroadcastProfileToActiveContactsAsync` so all linked Exchanges and active contacts receive the new profile revision and avatar `BlobReference`.
       * Update `CurrentPersonaService` reactively on `PersonaProfileUpdatedEvent` so the Left Rail footer updates immediately.
  3. **Active Identity Switcher Flyout (`shell-flow.md` §5)**:
     * Bind the Left-Rail multi-persona indicator/flyout to `ICurrentPersonaService` listing all personas launched for the current session (avatar, display name, unread count badge).
     * Selecting another active persona switches `ICurrentPersonaService` context (strictly respecting the No-Quick-Jump rule: re-filters Left Rail relays, pending requests, and Right Sidebar conversations without jumping directly into a chat while background drain/outbox workers continue for all active personas).
* **Verification Gate**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~Profile|FullyQualifiedName~Avatar|FullyQualifiedName~CurrentPersona"`
  * Updating a persona's display name, bio, or PNG avatar in Desktop propagates over a relay to a connected peer and renders in both conversation roster and chat transcript.

---

### [DESK-10] 1:1 & Group V2 Request Lifecycle Parity (Create, Invite, Accept, Reject, Block & Chat)
* **Goal**: Achieve full Desktop parity with `Percolator.Simulator` for creating, receiving, accepting, rejecting, and blocking 1:1 connection requests and Group V2 invitations, and exchanging E2EE messages in both 1:1 and Group V2 channels.
* **QMS Traceability**: `DEP-DESKTOP-UNSOLICITED-CONSENT-GATE` (`SYS-CONTACT-CONSENT-GATE`), `DEP-DESKTOP-PEER-BLOCK-UI-SILENCE` (`SYS-BLOCK-WIRE-INDISTINGUISHABILITY`)
* **Governing Specs**: `[VIEW-001]`, `[VM-003]`, `[VM-006]`, `[VM-018]`, `[VM-019]`, `[UISS-005]`, `[R3-002]`
* **Scope & Deliverables**:
  1. **Register & Project Incoming Group V2 Invitations**:
     * Register `IGroupInvitationQueryService` (`SqlGroupInvitationQueryService`) and verify `IGroupChannelWorkflow` / `IGroupLifecycleService` registrations in `DesktopSessionServiceCollectionExtensions`.
     * Extend `InboundRequestStateService` (`IInboundRequestStateService`) to observe group-invitation arrival/resolution events alongside `InboundContactRequestReceivedEvent`, querying both `IPeerContactQueryService` (quarantined 1:1 requests) and `IGroupInvitationQueryService` (pending Group V2 invitations) into unified or sectioned read-only views and driving the combined `PendingCount` indicator on `[Pending Requests]`.
  2. **Unified `PendingRequestsPanelView` (1:1 & Group V2 Consent Actions)**:
     * Update `PendingRequestsPanelViewModel` and `PendingRequestsPanelView.axaml` to display:
       * **1:1 Contact Requests**: Requester avatar, display name, truncated `PublicIdentityId`, target Exchange name, and cryptographic key fingerprint, with **Accept**, **Reject**, and **Block** actions (`IInboundConnectionWorkflow`).
       * **Group V2 Invitations**: Group name, inviter display name/avatar, hosting Exchange name/endpoint (with `RelaySigningPublicKey` mismatch fail-closed handling and cross-unlinked-relay consent if applicable), with **Accept** and **Decline** actions (`IGroupChannelWorkflow`).
  3. **Group Creation Affordance & Reactive Conversation Convergence**:
     * Expose *"Create Group"* in `ChatsSidebarView` / Exchange context (opening `GroupCreationDialogViewModel` scoped to a linked Exchange and active contacts on/reachable via that Exchange).
     * Ensure `InboundConnectionWorkflow.AcceptRequestAsync` performs the accept-time `ProfileCapability` share-back so the initiator immediately learns the accepter's sealed-sender routing token and profile.
     * Ensure `ConversationStateService` observes Group V2 creation, invitation acceptance, membership/epoch updates (`GroupRosterSynchronizedApplicationEvent`, `GroupMemberRemovedApplicationEvent`), and `ChannelPayloadAppendedEvent` so new 1:1 and Group V2 chats appear immediately and send/receive messages reactively.
* **Verification Gate**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~InboundRequest|FullyQualifiedName~PendingRequests|FullyQualifiedName~Group"`
  * End-to-end 1:1 invite → accept → bidirectional chat and Group V2 create → invite → accept/decline → bidirectional group chat both succeed without manual restart or reload.

---

### [DESK-11] Entity Deletion & Teardown Workflows (Delete Persona, Delete Peer, Remove/Delete Relay)
* **Goal**: Provide complete, leak-free deletion and unlinking workflows for local personas, known remote peers, and remote or self-hosted Exchanges.
* **QMS Traceability**: `SYS-LOCK-TEARDOWN-AND-ZEROIZATION`, `SYS-BLOCK-WIRE-INDISTINGUISHABILITY`
* **Governing Specs**: `[VM-003]`, `[VM-006]`, `[UISS-005]`
* **Scope & Deliverables**:
  1. **Complete Persona Shred & Delete (`IPersonaDeletionWorkflow`)**:
     * Introduce `IPersonaDeletionWorkflow` (`PersonaDeletionWorkflow` in `Percolator.Application.Identities`) and invoke it from `PersonaDirectoryService.ShredAndDeleteAsync` (Screen 2 `DeletePersonaDialogViewModel`, disallowing deletion of a currently running persona without deactivating/relocking first or cleanly removing it from `IActiveIdentitySet` and `SessionScopeFactory` first).
     * Unlink the persona from every linked `RelayRegistration` (purging local self-hosted mailbox queues via `IRelayMailboxCapabilityStore.PurgeMailboxAsync` and best-effort calling `IRelayAccountManagementClient.DeleteAccountAsync` when requested/online).
     * Atomically purge all vault rows owned by `ownerIdentityId`: `IdentityProfile`, identity & private pre-keys (`ILocalIdentityKeyStore`, `IPrivatePreKeyStore`), `DirectRatchetSessionRecord`s, Group V2 sender keys & `AuthCredential`s, `DirectChannel`s / `GroupChannel`s / chat messages / reactions / group invitations, `PendingHandshake`s, `PeerContact`s, `PeerIdentityKeyPin`s, `PeerProfile`s & local avatar blobs, `PeerMailboxRouting` & `PeerDeviceRegistration` rows, outbox/pending-ingress spool rows, and `IDesktopSettingsRepository`.
  2. **Delete Known Remote Peer (`IPeerDeletionWorkflow`)**:
     * Introduce `IPeerDeletionWorkflow` (`PeerDeletionWorkflow` in `Percolator.Application.Connections`) exposed via conversation context menu and the Peer Inspector (*"Delete Contact"* vs. *"Block Contact"*):
       * Evicts any open `ChatViewModel` scopes for channels with `(ownerId, remotePeerId)` from `SessionScopeFactory` and clears drafts in `ChatDraftStateService`.
       * Deletes all 1:1 `DirectChannel`s and local chat transcripts/tombstones with `remotePeerId`, deletes `DirectRatchetSessionRecord`s, `PeerMailboxRouting` capabilities, `PeerDeviceRegistration` entries, `PendingHandshake`s, `PeerProfile` & orphaned avatar blobs, and the `PeerContact` row (when *Deleting*, also removes the `PeerIdentityKeyPin` row so a future fresh invite starts clean; when *Blocking*, retains `PeerContact` in `Blocked` state + pinned key per `SYS-BLOCK-WIRE-INDISTINGUISHABILITY`).
       * Publishes a `PeerContactDeletedEvent` so `ConversationStateService` and `IShellNavigationStateService` immediately clear the deleted peer from the sidebar and active pane.
  3. **Remove / Delete Relay (Remote Unlink & Self-Hosted Exchange Deletion)**:
     * Wire the Left-Rail relay right-click *"Remove Relay"* action (reusing `StopUsingExchangeDialogWindow` confirmation) and Screen 2 Exchange deletion (`ExchangeManageViewModel`):
       * **Unlink Persona from Exchange**: Calls `IRelayDirectory.UnlinkIdentityAsync` (purging local self-hosted mailbox envelopes or invoking remote `IRelayAccountManagementClient.DeleteAccountAsync` when confirmed), purges pending outbox items and deactivates/deletes `(ownerId, relayIdentityId)` channels as selected, and refreshes `RelayStateService` and `ConversationStateService`.
       * **Delete Exchange Registration**: When a user deletes a Self-Hosted Exchange on Screen 2 (or removes an Exchange with zero remaining linked personas), removes the `RelayRegistration`, deletes any self-hosted `IdentityRole.RelayHost` profile and signing keys, purges hosted capabilities/mailboxes, and deletes `_settings.DeleteAsync(relayIdentityId.Value, ct)`.
* **Verification Gate**:
  * `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --filter "FullyQualifiedName~Deletion"`
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~Delete|FullyQualifiedName~RelayState"`
  * Deleting a persona leaves zero rows for `ownerIdentityId` across vault tables; deleting a remote peer removes all 1:1 channels, sessions, profiles, and UI entries; removing/deleting a relay cleans up bindings, settings, and sidebar state.

---

### [DESK-12] Right-Anchored Profile, Group & Relay Inspector Drawer (Signal-Parity Key Verification)
* **Goal**: Replace the placeholder pane in `MainWindow.axaml` with a full 3-variant slide-over Inspector (`DirectPeer`, `Group`, `Relay`) backed by Signal-parity `IdentityVerificationStatus` persistence.
* **QMS Traceability**: `DEP-DESKTOP-OUT-OF-BAND-VERIFICATION` (`SYS-OUT-OF-BAND-SECURITY-CODE`), `DEP-DESKTOP-KEY-CHANGE-WARNING` (`SYS-KEY-CHANGE-TRUST-HALT`), `DEP-DESKTOP-PEER-BLOCK-UI-SILENCE` (`SYS-PEER-BLOCK-SILENT-DROP`)
* **Governing Specs**: `[STYLE-002]`, `[VIEW-001]`, `[VIEW-003]`, `[CB-001]`, `[VM-001]`, `[VM-003]`, `[VM-006]`, `[VM-018]`, `[R3-002]`, `[R3-004]`
* **Scope & Deliverables**:
  1. **Signal-Parity Verification Persistence on `IPeerIdentityKeyPinStore`**:
     * Mirror Signal's `IdentityTable` (`address, identity_key, timestamp, verified`): extend `PeerIdentityKeyPinEntity` and `IPeerIdentityKeyPinStore` with `IdentityVerificationStatus { Default = 0, Verified = 1, Unverified = 2 }` (and `VerifiedAtUtc`):
       * `Default`: Baseline TOFU state on `PinnedFirstUse`.
       * `Verified`: Explicitly set via `SetVerificationStatusAsync(localOwnerId, peerId, expectedKey, IdentityVerificationStatus)` when the user marks the 60-digit Safety Number verified—**bound strictly to `expectedKey`**.
       * `Unverified`: Set whenever an identity key rotation/reset is explicitly accepted after a prior pin (especially from `Verified`), surfacing an Identity Key Change Alert (`SYS-KEY-CHANGE-TRUST-HALT`) until the user reviews or re-verifies. Never carry `Verified` across a key change.
     * Expose pinned key bytes, computed 60-digit numeric Safety Number fingerprint, and `IdentityVerificationStatus` via a read-only CQRS query method on `IPeerContactQueryService`.
  2. **Inspector Models, ViewModel & View (`300 px` Slide-Over Drawer, `Ctrl+I` / Header Click)**:
     * Create `Features/Inspector/Models/DirectPeerInspectorModel.cs`, `GroupInspectorModel.cs`, `RelayInspectorModel.cs`.
     * Create `Features/Inspector/ViewModels/ProfileInspectorViewModel.cs` and `Features/Inspector/Views/ProfileInspectorView.axaml` (`.cs`), bound into `MainWindow.axaml`'s `InspectorSplitView.Pane` and driven by `IShellNavigationStateService` (`InspectorTargetKind`: `DirectPeer`, `Group`, `Relay`).
     * **Direct Peer Variant**:
       * Large `PeerAvatar`, remote display name, status/bio, and copyable `PublicIdentityId`.
       * Channel-level Disappearing Messages selector (*30s, 5m, 1h, 1d, 1w, 4w [default]* — **no "Off" / "Never" option** per `DEC-DESKTOP-DISAPPEARING-TIMER-DEFAULT`) wired to `IChatService.SetDisappearingTimerAsync`.
       * Per-conversation Notification Mute toggle presets (*1h, 8h, 1d, 7d, Always*) persisted in vault settings.
       * Contextual Safety Numbers section: Hidden during ordinary `Default` TOFU chat once verified/established per `shell-flow.md` (with an expandable *"View Safety Number"* action, and **automatically expanded with warning banner** when `IdentityVerificationStatus == Unverified` or key-mismatch alert fires), displaying the 60-digit fingerprint + *"Mark as Verified"* toggle.
       * Exchange Route Telemetry: Hosting Exchange display name, `RelayIdentityId`, pinned `RelaySigningPublicKey` fingerprint, and ping/status.
       * Contact Actions: *"Clear Chat History"*, *"Block Contact"*, and *"Delete Contact"* (`[DESK-11]`).
     * **Group V2 Variant**:
       * Group title, avatar, hosting Exchange pill, current SenderKey Epoch badge, and Disappearing Messages timer (editable by Admins via `IGroupLifecycleService.SetGroupDisappearingTimerAsync`, read-only for Members).
       * **Member Roster** with Admin / Member role badges and avatars (clicking a member switches inspector to that peer).
       * Group Actions: **Invite Member** (Admin), **Evict Member** (Admin, rotating SenderKey epoch), and **Leave Group**.
     * **Relay Variant**:
       * Exchange display name, endpoint URI, `RelayIdentityId`, pinned `RelaySigningPublicKey` fingerprint, Self-Hosted vs. Remote badge, connection status & roundtrip latency, linked mailbox status for the active persona, and *"Remove Relay"*.
* **Verification Gate**:
  * `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --filter "FullyQualifiedName~IdentityKeyPin"`
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~Inspector"`
  * Marking a peer Verified persists `IdentityVerificationStatus.Verified` against their exact `IdentityKey`; key change transitions status to `Unverified` and surfaces warning; Group V2 roster, admin eviction, and disappearing timers work end-to-end.

---

### [DESK-13] Relay Folders & Sidebar Drag-and-Drop Reordering
* **Goal**: Implement Left-Rail vertical reordering and collapsible Relay Folders, plus Right-Sidebar conversation drag-and-drop ordering, persisted per persona in the encrypted vault (`shell-flow.md` §§1–2).
* **QMS Traceability**: `INV-DESKTOP-PRESENTATION-MODELS`, `INV-DESKTOP-STATEFUL-PROJECTIONS`
* **Governing Specs**: `[STYLE-002]`, `[VIEW-001]`, `[CB-001]`, `[VM-003]`, `[VM-018]`, `[UISS-005]`
* **Scope & Deliverables**:
  1. **Vault Persistence for Sidebar Layout**:
     * Define per-persona layout state (ordered Left-Rail items mixing standalone `RelayIdentityId`s and `RelayFolderModel { FolderId, Name, IsExpanded, RelayIds }`, plus per-view `ChannelId` sort order) stored via `IDesktopSettingsRepository` / `IVaultSettingsStore`.
  2. **Left-Rail Relay Reordering & Relay Folders (`TransportsSidebarView`)**:
     * Implement drag-and-drop reordering of relays and folders in `RelayStateService` and `TransportsSidebarViewModel` / `TransportsSidebarView.axaml` (encapsulated in a clean attached behavior `Common/Behaviors/SidebarDragDropBehavior.cs` per `[CB-001]`).
     * Dropping one relay onto another creates a collapsible **Relay Folder**; relays can be dragged into or out of folders; right-clicking a folder provides *"Rename Folder"* and *"Ungroup Folder"*.
  3. **Right-Sidebar Per-Section Conversation Reordering (`ChatsSidebarView`)**:
     * Allow vertical drag-and-drop reordering of conversations within their respective `Direct Messages` or `Groups` section in `ChatsSidebarView.axaml`, persisting custom sort order per `(PersonaId, RelayIdentityId, Section)` in vault settings.
* **Verification Gate**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~Folder|FullyQualifiedName~Reorder"`
  * Relay order, folder grouping/renaming/ungrouping, and chat sort order survive persona switches and vault lock/unlock cycles.

---

### [DESK-14] Desktop System Integration, Native Notifications & Quick-Switcher (`Ctrl+K`)
* **Goal**: Deliver keyboard-first navigation (`Ctrl+K`, `Ctrl+Shift+L`, `Ctrl+I`), system tray stealth locking, and mute-aware native notifications without violating inbound handshake silence.
* **QMS Traceability**: `DEP-DESKTOP-SESSION-LOCK-ZEROIZATION` (`SYS-SESSION-LOCK-ZEROIZATION`), `DEP-DESKTOP-UNSOLICITED-CONSENT-GATE` (`SYS-CONTACT-CONSENT-GATE`)
* **Governing Specs**: `[VIEW-001]`, `[VIEW-004]`, `[VIEW-009]`, `[CB-001]`, `[CB-009]`, `[VM-003]`, `[VM-018]`, `[R3-004]`, `[R3-006]`
* **Scope & Deliverables**:
  1. **Global Quick-Switcher (`Ctrl+K` / `Ctrl+P`) & Shell Hotkeys**:
     * Create `Features/Shell/Models/QuickSwitcherItemModel.cs`, `Features/Shell/ViewModels/QuickSwitcherViewModel.cs`, and `Features/Shell/Views/QuickSwitcherDialog.axaml` (`.cs`).
     * Fuzzy-search across 1:1 peers, Group V2 conversations, linked Exchanges, and quick commands (*"Add Connection"*, *"Share Invitation"*, *"Lock Session"*), navigating immediately via `IShellNavigationStateService`.
     * Bind `Ctrl+Shift+L` (`LockSessionCommand`) and `Ctrl+I` (`ToggleInspectorCommand`) globally on `MainWindow`.
  2. **System Tray Integration**:
     * Configure Avalonia `TrayIcon` in `App.axaml` / `App.axaml.cs` with context menu actions: *"Open Percolator"*, *"Lock Session (Stealth)"* (enabled only while unlocked), and *"Exit"*, plus optional minimize-to-tray on `MainWindow` close.
  3. **Mute-Aware Native Notifications (`IPlatformNotificationBridge`)**:
     * Create `Common/Services/IPlatformNotificationBridge.cs` and `PlatformNotificationBridge.cs` (OS toast integration + in-app banner fallback).
     * Strictly enforce `INV-UNSOLICITED-CONNECTION-SILENCE`: **only** decrypted messages arriving in active, unmuted 1:1 or Group V2 conversations trigger notifications; quarantined 1:1 handshakes and pending Group V2 invitations never emit notifications or sounds. Notification payloads respect privacy when the window is unfocused.
* **Verification Gate**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~QuickSwitcher|FullyQualifiedName~Notification"`
  * `Ctrl+K` fuzzy-navigates to chats/exchanges; `Ctrl+Shift+L` and tray *"Lock Session"* execute full Stage-2 teardown; muted chats and inbound requests remain silent.

---

### [DESK-15] Headless UI, Architecture Guardrails & Simulator-Parity Verification Suite
* **Goal**: Lock in Desktop architectural invariants with IL/reflection boundary tests, headless Avalonia XAML verification, and deterministic end-to-end Simulator-parity workflow tests.
* **QMS Traceability**: Software Item Verification (IEC 62304 Clause 5.7)
* **Detailed Design**: Verifies `INV-DESKTOP-TWO-STAGE-HANDOFF`, `INV-DESKTOP-STEALTH-ACTIVATION-GATE`, `INV-DESKTOP-PRESENTATION-MODELS`, `INV-DESKTOP-STATEFUL-PROJECTIONS`, `INV-DESKTOP-THREAD-DISCIPLINE`, `DEC-DEBOUNCED-DROP-RELOAD`, `DEC-LRU-SESSION-SCOPES`, `DEC-EXECUTABLE-SESSION-COMPOSITION`
* **Governing Specs**: `[VM-003]`, `[VM-006]`, `[VM-010]`, `[VM-011]`, `[VM-018]`, `[VM-019]`, `[R3-009]`
* **Scope & Deliverables**:
  1. **Desktop Architecture Boundary Tests (`DesktopArchitectureBoundaryTests.cs`)**:
     * Reflection and IL bytecode guardrails in `Percolator.Desktop.Tests` enforcing:
       * **Zero Domain Repository Leaks (`[VM-006]`)**: No Desktop ViewModel or UI State Service ctor-injects or resolves `*Repository` interfaces from `Percolator.Domain` or `Percolator.Infrastructure.Persistence`.
       * **Zero Service-Locator Leaks (`[VM-003]`)**: No Desktop ViewModel injects `IServiceProvider` or `IServiceScopeFactory`, and no ViewModel constructor uses nullable default service parameters (`= null`).
       * **Zero `Task.Delay` Synchronization Sleeps (`[VM-010]`)**: Scans `Percolator.Desktop.Tests` test methods and async state machines to ban wall-clock `Task.Delay` polling sleeps in favor of `FakeTimeProvider` and event-driven R3 / `TaskCompletionSource` waits.
  2. **Avalonia Headless View & Compiled-Binding Suite**:
     * Inflate `StartupWindow`, `IdentityGateView`, `MainWindow`, `TransportsSidebarView`, `ChatsSidebarView`, `ChatView`, `ProfileInspectorView`, `PendingRequestsPanelView`, `PersonaProfileDrawerView`, and `QuickSwitcherDialog` under `Avalonia.Headless.NUnit`, verifying compiled bindings, keyboard shortcuts, and window handoff/relock cycles.
  3. **End-to-End Desktop Parity Flow Suite**:
     * Deterministic two-persona in-process relay parity tests exercising: create persona → start self-hosted exchange → publish keys & profile (with PNG avatar) → v3 invite URI → 1:1 request & accept → 1:1 chat & profile/avatar update → Group V2 create/invite/accept/chat/evict → Safety Number verification → delete peer / remove relay / delete persona.
* **Verification Gate**:
  * `dotnet test source/Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj` passes 100% with zero `Task.Delay` sleeps and zero architectural boundary violations.

---

## 5. Port-to-Adapter Realization Matrix

| Interface / Port | Layer / Source | Concrete Realization / Adapter | Status / Ticket |
| :--- | :--- | :--- | :--- |
| `IDatabaseUnlockCoordinator` | Application Ports | `SqlCipherDatabaseUnlockCoordinator` (Infrastructure) | Completed Foundation |
| `ISessionHostFactory` | Application Ports | `DesktopStage2SessionFactory` (Desktop) | Completed Foundation |
| `IAuthenticatedSession` | Application Ports | `AuthenticatedSession` (Infrastructure) | Completed Foundation |
| `IWindowHandoffCoordinator` | Desktop Windowing | `WindowHandoffCoordinator` | Completed Foundation |
| `IShellWindowGeometryStore` | Desktop Windowing | `VaultShellWindowGeometryStore` | Completed Foundation |
| `IShellNavigationStateService` | Desktop Navigation | `ShellNavigationStateService` | Completed Foundation |
| `ICurrentPersonaService` | Desktop Services | `CurrentPersonaService` | Completed Foundation (`[DESK-09]` switcher/events) |
| `IRelayStateService` | Desktop Transports | `RelayStateService` | Completed Foundation (`[DESK-08]`, `[DESK-13]`) |
| `IInboundRequestStateService` | Desktop Transports | `InboundRequestStateService` | Completed Foundation (`[DESK-10]` Group V2 invites) |
| `IConversationStateService` | Desktop Chats | `ConversationStateService` | Completed Foundation (`[DESK-08]`, `[DESK-10]`) |
| `IChatDraftStateService` | Desktop Chats | `ChatDraftStateService` | Completed Foundation |
| `ISessionScopeFactory` | Desktop Chats | `SessionScopeFactory` | Completed Foundation |
| `IPersonaProvisioningService` | Application Identities | `PersonaProvisioningService` | Completed Foundation |
| `IRelayLinkWorkflow` | Application Delivery | `RelayLinkWorkflow` | `[DESK-08]` |
| `IPreKeyMaintenanceService` | Application Delivery | `PreKeyMaintenanceService` | `[DESK-08]` |
| `IPeerProfileQueryService` | Apps Chat Profiles | `PeerProfileQueryService` | `[DESK-09]` |
| `IProfileSyncWorkflow` | Apps Chat Profiles | `ProfileSyncWorkflow` | Completed Foundation (`[DESK-08]`, `[DESK-09]`) |
| `IBlobStorageService` | PluginSdk | `EncryptedBlobStorageService` (Infrastructure) | Completed Foundation (`[DESK-09]` avatars) |
| `IPersonaRelayQueryService` | Application Delivery | `SqlPersonaRelayQueryService` (Infrastructure) | Completed Foundation |
| `IPeerContactQueryService` | Application Ports | `SqlPeerContactQueryService` (Infrastructure) | Completed Foundation (`[DESK-12]` verification projection) |
| `IGroupInvitationQueryService` | Apps Chat Groups | `SqlGroupInvitationQueryService` (Infrastructure) | `[DESK-10]` (wire into Desktop DI & UI) |
| `IConversationListQueryService` | Apps Chat Messaging | `SqlConversationListQueryService` (Infrastructure) | Completed Foundation |
| `IChatMessageQueryService` | Apps Chat Messaging | `SqlChatMessageQueryService` (Infrastructure) | Completed Foundation |
| `IOutboundConnectionWorkflow` | Application Connections | `OutboundConnectionWorkflow` | Completed Foundation |
| `IInboundConnectionWorkflow` | Application Connections | `DesktopInboundConnectionWorkflow` / `InboundConnectionWorkflow` | Completed Foundation (`[DESK-10]` share-back) |
| `IGroupChannelWorkflow` | Application Groups | `GroupChannelWorkflow` | `[DESK-10]` |
| `IGroupLifecycleService` | Apps Chat Groups | `GroupLifecycleService` | `[DESK-10]`, `[DESK-12]` |
| `IChatService` | Apps Chat Messaging | `ChatService` | Completed Foundation (`[DESK-12]` timers) |
| `IPersonaDeletionWorkflow` | Application Identities | `PersonaDeletionWorkflow` | `[DESK-11]` |
| `IPeerDeletionWorkflow` | Application Connections | `PeerDeletionWorkflow` | `[DESK-11]` |
| `IRelayAccountManagementClient` | Application Ports | `GrpcRelayAccountManagementClient` (Infrastructure) | Completed Foundation (`[DESK-11]` remote delete) |
| `IPeerIdentityKeyPinStore` | Application Ports | `SqlitePeerIdentityKeyPinStore` (Infrastructure) | `[DESK-12]` (`IdentityVerificationStatus`) |
| `IPlatformNotificationBridge` | Desktop Services | `PlatformNotificationBridge` | `[DESK-14]` |

---

## 6. Developer Tooling & Simulator Interoperability

Multi-peer network topologies, chaos scenarios, and protocol telemetry inspection are exercised in the standalone companion project **`Percolator.Simulator`**.

`Percolator.Desktop` contains **zero simulator code** or mock transport interceptors. Desktop interoperates directly over gRPC/TLS 1.3 with Exchanges hosted by `Percolator.Simulator` (or Desktop's own Self-Hosted Exchanges) on loopback `127.0.0.1` ports (`5100–5199`) using canonical v3 `percolator://invite/...` URIs and `GetRelayIdentity` proof-of-possession pinning.
