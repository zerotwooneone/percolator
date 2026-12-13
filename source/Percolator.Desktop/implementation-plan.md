# Percolator.Desktop Implementation Plan

---

## 1. Executive Summary & Core Architectural Invariants

`Percolator.Desktop` is the cross-platform desktop UI for the Percolator peer-to-peer ecosystem, targeting **Windows, Linux, and macOS** using **Avalonia UI 11.2**, **FluentAvalonia 2.1**, **CommunityToolkit.Mvvm 8.4**, **R3 1.3.1**, **R3Extensions.Avalonia 1.3.1**, and **ObservableCollections.R3 3.3.4** on **.NET 10**.

### 1.1 Architectural & Security Invariants

1. **Two-Stage Container Architecture & Zero-Repository Pre-Unlock Gate (`DEP-DESKTOP-TWO-STAGE-CONTAINER-LIFECYCLE`, `DEP-DESKTOP-STARTUP-VAULT-AUTHENTICATION`, `INV-DESKTOP-TWO-STAGE-HANDOFF`)**:
   * **Unified Encrypted SQLite (`percolator.db`)**: All application data resides in a single database encrypted with SQLCipher AES-256-CBC with WAL mode (`DEC-SQLITE-WAL-PRAGMAS`).
   * **Bootstrap Container (Root DI)**: On startup, `App.axaml.cs` builds a lightweight container hosting only core presentation and bootstrap infrastructure (`IWindowManager`, `IWindowHandoffCoordinator`, `ICryptoEngine`, `IDateTimeProvider`, and `IDatabaseUnlockCoordinator`). **Zero SQLite DbContexts, repositories, or background sync workers exist in memory prior to unlock.**
   * **Unified Startup Frame ($480 \times 600\text{ px}$)**:
     * Screen 1 (Vault Setup / Unlock) and Screen 2 (Identity Gate) share a single centered window frame to eliminate screen flashing or awkward window resizing during startup.
     * *First-Time Setup (`DatabaseSetupStatus.Uninitialized`)*: Guides the user to create a master password and optional emergency duress passphrase. An empty master password (`""`) triggers an explicit confirmation dialog before vault initialization.
     * *Subsequent Launches (`DatabaseSetupStatus.Locked`)*: Presents the passphrase field requiring explicit unlock.
     * *Duress Kill Switch & Decoy Transition (`DEC-TWIN-SLOT-DURESS-HEADER`)*: Entering an established duress passphrase cryptographically shreds the real vault key and header in $< 2\text{ ms}$, creates a valid decoy database encrypted with the duress key, and transitions seamlessly into Screen 2 (State 2B: Empty Vault) with zero error popups, alert badges, or forensic crash indicators.
   * **Canary Verification & Post-Unlock Schema Initialization (`DEC-CANARY-ERROR26-UNWRAP`)**:
     * Derives a 256-bit candidate key using Argon2id ($m=64\text{ MB}$, $t=3\text{ iterations}$, $p=4\text{ lanes}$, `DEC-ARGON2ID-PARAMETERS`) and evaluates AEAD slots.
     * Validates passphrase with an isolated canary query `SELECT count(*) FROM sqlite_master;`, explicitly trapping native error code `26` (`SQLITE_NOTADB`).
     * On success, `IDatabaseMigrator` applies the current EF Core model DDL cleanly via `GenerateCreateScript()`. During active `DESK-07-*` development, **no EF Core migrations or ad-hoc `ALTER TABLE` upgrade scripts are used**—modify entities and `PercolatorDbContext.OnModelCreating` directly and delete local `.db` files when schema changes.
   * **Authenticated Host (`IHost`)**:
     * Instantiates a child `IHost` containing `PercolatorDbContext`, connection pools with native `SQLitePCL.raw.sqlite3_key` interceptor (`DEC-PINNED-SQLITE-KEY`), domain repositories, and background workers.
     * `await session.StartAsync()` automatically discovers and launches all registered `IHostedService` instances.
   * **Window Handoff & Relocking (`DEP-DESKTOP-SESSION-LOCK-ZEROIZATION`)**:
     * On identity selection confirmation, `StartupWindow` closes and `MainWindow` ($1200 \times 800\text{ px}$) opens, restoring user window geometry.
     * Session lock or app exit triggers `session.StopAsync()`, flushes connection pools via `SqliteConnection.ClearAllPools()`, zeroizes the key buffer via `CryptographicOperations.ZeroMemory`, disposes the authenticated `IHost`, closes `MainWindow`, and re-opens `StartupWindow` in Screen 1B unlock state.
2. **Total Network Stealth Startup Invariant (`DEP-DESKTOP-PRE-ACTIVATION-STEALTH`, `INV-DESKTOP-STEALTH-ACTIVATION-GATE`)**:
   * On launch, the application operates in **total network stealth**—zero sockets bound, zero UDP DHT packets, zero STUN probes, and zero Kestrel/gRPC listeners active.
   * Sockets bind **only after** database unlock and explicit persona confirmation in Screen 2 (`IdentityGateView`).
   * Session lock or deactivating all personas immediately terminates all listening sockets and tears down active network sessions, returning the application to stealth mode.
3. **Inbound Connection Silence Invariant (`DEP-DESKTOP-UNSOLICITED-CONSENT-GATE`, `DEC-PULL-BASED-CONSENT-STAGING`, `DEP-DESKTOP-PEER-BLOCK-UI-SILENCE`)**:
   * Inbound unsolicited connections or handshake offers **must never** interrupt the user with OS toasts, audio pings, or popup modals.
   * Inbound requests illuminate a subtle indicator light on the Pending Requests button at the top of the Left Sidebar; user review is entirely pull-based.
4. **Domain Purity & Presentation Model Isolation (`DEP-DESKTOP-SEGREGATION-ROLE`, `INV-DESKTOP-PRESENTATION-MODELS`)**:
   * `Percolator.Domain` is strictly isolated from UI dependencies (zero UI interfaces, zero dispatcher calls, zero snapshotting methods on domain entities).
   * All reactive UI models live exclusively in `Percolator.Desktop.Features.*.Models`.
   * Presentation models implement `.ToSnapshot()` returning immutable C# `record` types for lock-free background reads, caching, and export.
5. **State Ownership Boundary (`INV-DESKTOP-STATEFUL-PROJECTIONS`, `INV-DESKTOP-THREAD-DISCIPLINE`)**:
   * **Local State (Owned by ViewModels)**: Transient view state (input text, validation errors, accordion expansion, dialog visibility, scroll offsets) is private to the ViewModel.
    * **Shared State (Owned by Stateful UI Services)**: Cross-cutting presentation state (active persona, configured relays, quarantined consent queue, conversation directory, and volatile drafts) is owned exclusively by singleton/scoped **Stateful UI Services** (`CurrentPersonaService`, `RelayStateService`, `InboundRequestStateService`, `ConversationStateService`, `ShellNavigationStateService`, `ChatDraftStateService`, `DiscoveryStateService`, `FileTransferStateService`, `TimelineCardStateService`).
   * Stateful UI Services are **100% UI-agnostic**—they operate on background worker threads, guard mutations with concurrency gates (`lock` / `SemaphoreSlim`), and expose canonical read-only synchronized views (`ISynchronizedView<TSource, TView>`) or `IReadOnlyList<T>` (`[UISS-002]`, `[UISS-005]`).
6. **Volatile Draft & LRU ViewModel Caching (`DEP-DESKTOP-VOLATILE-DRAFT-ISOLATION`, `DEC-LRU-SESSION-SCOPES`, `DEC-DEBOUNCED-DROP-RELOAD`)**:
   * The desktop application maintains an in-memory `ChatDraftStateService` and an LRU cache of recently active `ChatViewModel` instances (capacity 3–5).
   * Switching between chats or personas restores unsent message drafts, scroll positions, and attachment states from volatile memory without database re-fetching or schema pollution.
7. **Strict R3 Reactive Programming Rules (`R3-001` through `R3-014`)**:
   * **Avalonia Dispatcher Integration (`R3-001`)**: Configured in `Program.cs` via `.UseR3()`, wiring `AvaloniaDispatcherTimeProvider` and `AvaloniaDispatcherFrameProvider` into `ObservableSystem`.
   * **Filter Early, Marshal Late (`R3-002`, `R3-011`)**: Perform filtering, deduplication, debounce, and sorting on background worker threads; only marshal to the UI thread at the terminal step via `.ObserveOnCurrentSynchronizationContext()` or `.ObserveOnUIThread()`.
   * **Throttle the Firehose (`R3-007`)**: High-frequency streaming events (network packet rates, DHT search hops, file piece bitfields) must be sampled (`.Sample(TimeSpan.FromMilliseconds(16), _timeProvider)`) to protect the UI thread from 60fps+ inundation.
8. **CQRS Read Model Boundary & Domain Repository Prohibition (`[VM-006]`, `anti-shortcut-discipline` Rule 6)**:
   * **Strict CQRS Read Rule**: UI State Services and ViewModels MUST NEVER inject write-side domain aggregate repositories (`*Repository`) to load data for UI display.
   * **Mandatory Query Services**: All UI list populations and read projections MUST consume dedicated CQRS Query Services (`*QueryService`: `IPersonaRelayQueryService`, `IPeerContactQueryService`, `IConversationListQueryService`, `IChatMessageQueryService`, `IPeerProfileQueryService`) returning flat, immutable read models (`*ReadModel`). Domain repositories are reserved strictly for transactional write operations inside application workflows.
9. **Zero-Tolerance Anti-Shortcut Disciplines (`[VM-003]`, `[VM-018]`, `[VM-019]`, `[UISS-002]`, `[UISS-005]`, `[UISS-006]`)**:
   * **Mandatory Constructor DI (`[VM-003]`)**: All required dependencies must be non-nullable constructor parameters validated with `ArgumentNullException.ThrowIfNull(dep)`. Nullable defaults (`dep = null`) or default mock fallbacks to take shortcuts in tests are strictly prohibited.
   * **Prohibition Against Synthetic In-Memory Databases (`anti-shortcut-discipline` Rule 2)**: Storing mutable dictionaries of all messages or contacts in RAM as a duplicate database is strictly prohibited. Historical data resides in encrypted SQLite; UI State Services manage only shared *transient* presentation state.
   * **Ban `GlobalUsings.cs` Catch-All Shims**: Adding `global using` directives (`GlobalUsings.cs`) to mask missing `using` statements after moving/renaming types is strictly prohibited. Large symbol/namespace moves must be scoped as an isolated ticket (or isolated initial step) followed by a `dotnet build Percolator.sln` compiler-error fix loop updating explicit `using` directives across every source and test project.
   * **Compiler-Driven Refactoring & Deferred Whole-Solution Verification**: Deleting or relocating legacy symbols to expose all call sites via compiler errors is a valid refactoring workflow; full solution-wide test execution and simulator replay verification sit at the phase gate (`[DESK-07-F]`) rather than requiring every intermediate step to pass all cross-cutting suites.
   * **Safe Collection Event Dispatching (`[VM-019]`)**: When calling `view.ToNotifyCollectionChanged(...)`, conditionally pass `SynchronizationContextCollectionEventDispatcher.Current` only if `SynchronizationContext.Current != null`. Unconditional access throws `TypeInitializationException` in unit tests.
   * **Compiled Bindings Contract (`[VM-018]`)**: All Views and `DataTemplate` roots must specify explicit `x:DataType` to prevent runtime reflection fallback.

---

## 2. Technology Stack & Component Architecture

| Component | Library / Framework | Architectural Purpose |
| :--- | :--- | :--- |
| **UI Framework** | Avalonia UI 11.2 | Cross-platform XAML rendering engine for Windows, Linux, and macOS |
| **Control System** | FluentAvalonia 2.1 | Fluent v2 WinUI styling, `FluentAvaloniaTheme`, dynamic palettes, `ContentDialog` |
| **Session Lifecycle** | `IWindowHandoffCoordinator` | Orchestrates two-stage DI transition, startup-to-shell window swap, and secure relock |
| **Privacy & Security** | `INetworkStealthGate` | Gated listener activation ensuring zero open ports until persona confirmation |
| **Port Leasing** | `IPortReservationService` | Dynamic port availability probing, conflict detection, and auto-leasing |
| **Draft Caching** | `IChatDraftStateService` | Volatile in-memory draft, scroll offset, and attachment caching |
| **Iconography** | Segoe Fluent Icons + FiraCode Nerd Font | Fluent icons for UI controls; embedded Nerd Font for P2P mesh & route telemetry |
| **Custom UI Primitives** | `PeerAvatar`, `StatusChip`, `Badge`, `PieceMapControl` | Reusable controls for presence, route pills, notification badge, and chunk canvas |
| **Session Scoping** | `SessionScopeFactory` | LRU-cached child DI scopes for active conversation ViewModels (`DEC-LRU-SESSION-SCOPES`) |
| **Data Synchronization** | `ReloadCoordinator` | Debounced reactive query batching with `AwaitOperation.Drop` (`DEC-DEBOUNCED-DROP-RELOAD`) |
| **MVVM Tooling** | CommunityToolkit.Mvvm 8.4 | Source-generated `[ObservableProperty]`, `[RelayCommand]` |
| **Reactive Pipelines** | R3 (v1.3.1) + R3Extensions.Avalonia | Reactive pipelines and Avalonia Dispatcher providers |
| **Collection Sync** | ObservableCollections.R3 (v3.3.4) | Synchronized collection projections and free-threaded `ObservableList<T>` |
| **Hosting & DI** | `Microsoft.Extensions.Hosting` | Two-stage dependency injection (`BootstrapContainer` vs. `AuthenticatedHost`) |
| **Domain & App Core** | `Percolator.Domain`, `Percolator.Application` | Core messaging, cryptographic identities, session managers |
| **App Plugins** | `Percolator.Apps.Chat`, `Percolator.Apps.Discovery`, `Percolator.Apps.FileTransfer` | Modular P2P feature applications |

---

## 3. UI Directory Structure & Layout

```
Percolator.Desktop/
├── Assets/                               # Embedded resources & fonts
│   └── Fonts/
│       └── FiraCodeNerdFontMono-Regular.ttf
├── Common/
│   ├── Behaviors/                        # Badge.cs (attached properties for count & pulse)
│   ├── Controls/                         # NerdGlyph.cs, NerdIcon.cs, NerdIconSource.cs, PeerAvatar, StatusChip
│   ├── Converters/                       # IdentityHashToBrushConverter, RouteToColorConverter
│   ├── Navigation/                       # INavigationService.cs, NavigationService.cs
│   ├── Services/                         # NetworkStealthGate, PortReservationService, SystemDateTimeProvider
│   ├── Storage/                          # IDesktopSettingsRepository.cs, VaultDesktopSettingsRepository.cs
│   ├── Styles/                           # Spacing.axaml, CustomStyles.axaml
│   └── Windowing/                        # IWindowManager.cs, WindowManager.cs, IWindowHandoffCoordinator.cs, WindowHandoffCoordinator.cs
├── Features/
│   ├── Startup/                          # Screen 1 & Screen 2 Container ($480x600)
│   │   ├── Models/                       # StartupStateModel.cs, SelectablePersonaModel.cs
│   │   ├── ViewModels/                   # StartupHostViewModel.cs, VaultSetupViewModel.cs, VaultUnlockViewModel.cs, IdentityGateViewModel.cs, CreatePersonaDialogViewModel.cs, DeletePersonaDialogViewModel.cs
│   │   └── Views/                        # StartupWindow.axaml, VaultSetupView.axaml, VaultUnlockView.axaml, IdentityGateView.axaml, CreatePersonaDialog.axaml, DeletePersonaDialog.axaml
│   ├── Shell/                            # Screen 3 Main Shell Frame ($1200x800)
│   │   ├── Models/                       # QuickSwitcherItemModel.cs
│   │   ├── ViewModels/                   # MainWindowViewModel.cs, QuickSwitcherViewModel.cs
│   │   └── Views/                        # MainWindow.axaml, QuickSwitcherDialog.axaml
│   ├── Transports/                       # Screen 3 Left Sidebar (Transports, Relays, Pending Handshakes)
│   │   ├── Models/                       # TransportChannelModel.cs, PendingHandshakeModel.cs
│   │   ├── Services/                     # IPeerConnectionStateService.cs, PeerConnectionStateService.cs
│   │   ├── ViewModels/                   # TransportsSidebarViewModel.cs, PendingRequestsPanelViewModel.cs, AddConnectionDialogViewModel.cs
│   │   └── Views/                        # TransportsSidebarView.axaml, PendingRequestsPanelView.axaml, AddConnectionDialog.axaml
│   ├── Chats/                            # Screen 3 Right Sidebar (Contextual Chats) & Messaging View
│   │   ├── Controls/                     # ChatComposer.axaml, ReactionPickerFlyout.axaml
│   │   ├── Models/                       # ConversationSummaryModel.cs, ChatMessageModel.cs, ChatMessageSnapshot.cs
│   │   ├── Services/                     # IChatStateService.cs, ChatStateService.cs, IChatDraftStateService.cs, ChatDraftStateService.cs, ChatReloadCoordinator.cs, SessionScopeFactory.cs
│   │   ├── ViewModels/                   # ChatsSidebarViewModel.cs, ChatViewModel.cs, ChatMessageViewModel.cs, GroupCreationDialogViewModel.cs
│   │   └── Views/                        # ChatsSidebarView.axaml, ChatView.axaml, GroupCreationDialog.axaml
│   ├── Inspector/                        # Screen 3 Right-Anchored Inspector Drawer (Signal-inspired)
│   │   ├── Models/                       # PeerProfileInspectorModel.cs, RelayInspectorModel.cs
│   │   ├── ViewModels/                   # ProfileInspectorViewModel.cs
│   │   └── Views/                        # ProfileInspectorView.axaml
│   ├── Discovery/                        # Sovereign Peer Discovery & Telemetry
│   │   ├── Models/                       # DiscoveredPeerModel.cs, BlindedRendezvousModel.cs, SwarmTelemetryModel.cs
│   │   ├── Services/                     # IDiscoveryStateService.cs, DiscoveryStateService.cs
│   │   ├── ViewModels/                   # DiscoveryViewModel.cs, DiscoveredPeerItemViewModel.cs
│   │   └── Views/                        # DiscoveryView.axaml
│   ├── FileTransfer/                     # P2P Swarm File Sharing & In-Chat Cards
│   │   ├── Controls/                     # PieceMapControl.axaml (direct DrawingContext bitfield rendering)
│   │   ├── Models/                       # FileTransferTaskModel.cs, TransferBitfieldSnapshot.cs
│   │   ├── Services/                     # IFileTransferStateService.cs, FileTransferStateService.cs
│   │   ├── ViewModels/                   # FileTransferViewModel.cs, TransferTaskItemViewModel.cs
│   │   └── Views/                        # FileTransferView.axaml
│   ├── Timeline/                         # Plugin Timeline & Card Host
│   │   ├── Models/                       # TimelineCardModel.cs, TimelineActionModel.cs
│   │   ├── Services/                     # ITimelineCardStateService.cs, TimelineCardStateService.cs, DesktopTimelinePostSink.cs, DesktopPluginActionHandler.cs
│   │   ├── ViewModels/                   # TimelineViewModel.cs, TimelineCardViewModel.cs
│   │   └── Views/                        # TimelineView.axaml
│   └── Settings/                         # Identity, Security, Network & Display Settings
│       ├── ViewModels/                   # SettingsViewModel.cs
│       └── Views/                        # SettingsView.axaml
├── ViewModels/
│   └── ViewModelBase.cs                  # ObservableObject + DisposableBag base class
├── App.axaml                             # Styles, FluentAvalonia theme, merged resource dictionaries
├── App.axaml.cs                          # App bootstrap, R3 unhandled exceptions, DI composition root
├── Program.cs                            # Avalonia entry point with .UseR3()
└── Percolator.Desktop.csproj
```

---

## 4. Sequential Implementation Chunks

```mermaid
flowchart TD
    F["Completed Foundation: [DESK-01]-[DESK-07-C] (Relay-Only & Signal-Parity Protocol)"]
    C8["[DESK-08] Right-Anchored Profile & Connection Inspector Drawer"]
    C10["[DESK-10] Swarm File Transfer Dashboard & In-Chat PieceMap Canvas (Apps.FileTransfer)"]
    C11["[DESK-11] Timeline Cards & PluginSdk Integration (PluginSdk)"]
    C12["[DESK-12] Desktop System Integration, Native Notifications & Quick-Switcher (Ctrl+K)"]
    C13["[DESK-13] Headless UI & Comprehensive Verification Test Suite"]

    F --> C8 --> C10 --> C11 --> C12 --> C13
```

---

### Completed Foundation (`[DESK-01]` - `[DESK-07-C]`)

- **`[DESK-01]` through `[DESK-07-C]`** (shell frame, vault gate/duress, multi-persona gate, two-stage DI/relocking, left rail, conversation directory, chat transcript/drafts, CQRS read models, inbound consent, and 0-RTT profile return-route) are completed in git history.
- **Current Transport & Protocol Baseline**: Direct P2P messaging/handshakes, `OutboundPendingRetryWorker`, `RelayGroupStreamWorker`/`SubscribeGroupStream`, `BlindedRoutingToken`, per-message `ExpireAfterSeconds`, and `Apps.Discovery` stranger discovery have been **deleted**. All messaging uses **Relay-Only Transport** with **Signal-parity Sealed Sender v1/v2 MRM, `GroupSendEndorsement`, and channel-level disappearing timers**.
- Treat [`Percolator.Desktop/spec/Design.md`](spec/Design.md) as the authoritative architectural reference; only the remaining Desktop UI chunks (`[DESK-08]` onward) are listed below.

---

### [DESK-08] Right-Anchored Profile & Connection Inspector Drawer
* **QMS Traceability**: `DEP-DESKTOP-OUT-OF-BAND-VERIFICATION` (allocates `SYS-OUT-OF-BAND-SECURITY-CODE`), `DEP-DESKTOP-KEY-CHANGE-WARNING` (allocates `SYS-KEY-CHANGE-TRUST-HALT`), `DEP-DESKTOP-PEER-BLOCK-UI-SILENCE` (allocates `SYS-PEER-BLOCK-SILENT-DROP`)
* **Detailed Design**: `INV-DESKTOP-PRESENTATION-MODELS`, `INV-DESKTOP-THREAD-DISCIPLINE`
* **Governing Specs**: `[STYLE-002]`, `[STYLE-005]`, `[STYLE-006]`, `[VIEW-001]`, `[VIEW-003]`, `[CB-001]`, `[CB-004]`, `[VM-001]`, `[VM-002]`, `[VM-003]`, `[VM-005]`, `[VM-010]`, `[VM-014]`, `[R3-002]`, `[R3-004]`, `[R3-005]`
* **Target Deliverables**:
  * Create: `Features/Inspector/Models/PeerProfileInspectorModel.cs`, `RelayInspectorModel.cs`
  * Create: `Features/Inspector/Views/ProfileInspectorView.axaml` & `Features/Inspector/Views/ProfileInspectorView.axaml.cs`
  * Create: `Features/Inspector/ViewModels/ProfileInspectorViewModel.cs`
  * Modify: `Features/Shell/Views/MainWindow.axaml` (bind inspector `SplitView.Pane` to `ProfileInspectorView`)
* **Acceptance Criteria**:
  * $300\text{ px}$ slide-over inspector drawer toggled via chat header, context menu, or keyboard shortcut (`Ctrl+I`).
  * Direct Peer Inspector Variant:
    * Profile summary: large avatar/identicon, remote display name, copyable truncated Identity ID.
    * Disappearing Messages timer selector (*30s, 5m, 1h, 1d, 1w, 4w [default]* — **no "Off" / "Never" option** per `DEC-DESKTOP-DISAPPEARING-TIMER-DEFAULT` in `spec/Design.md`), wired to channel-level `IChatService.SetDisappearingTimerAsync` (1:1) and Admin-only `IGroupLifecycleService.SetGroupDisappearingTimerAsync` (Group V2, receipt-based non-retroactive expiration).
    * Notification mute toggle presets (*1h, 8h, 1d, 7d, Always*).
    * Contextual Safety Numbers panel: Hidden by default; visible only when handshake is unverified or an Identity Key Change Alert is triggered; displays 60-digit fingerprint with *"Mark as Verified"* toggle.
    * Route Telemetry: Exchange-only route pill (Relay Name, pinned TLS / `RelaySigningPublicKey` status, and live roundtrip ping — zero Direct LAN/STUN messaging paths).
    * Untrusted External Endpoint Consent (`HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`): Explicit user-consent prompt before fetching a profile or attachment from an unlinked external relay (`TrustedEndpointValidator` → `RequiresUserConsent`).
    * Cross-Relay Identity Warning (`HAZ-CROSS-RELAY-IDENTITY-CORRELATION`): Warning prompt before linking an existing `PublicIdentityId` to an additional Sovereign Relay.
    * Contact Actions: *"Clear Chat History"* and *"Block Contact"* (`SYS-BLOCK-WIRE-INDISTINGUISHABILITY`).
  * Relay Inspector Variant: Relay URI, connection status, latency, hosted mailboxes, and member roster. *(Multi-device management UI for `ListDevices`/`UnlinkDevice`/`GetDeviceProvisioningCode`/`DeleteAccount` is deferred to the future `SYS-MULTI-DEVICE-SYNC` epic.)*
* **Verification Gate**:
  * `dotnet test Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~Inspector"`
  * Verifies safety numbers hidden by default and displayed on key change; disappearing timer defaults to 28 days with no "Off"/"Never" option; route telemetry reflects Exchange status; blocking contact destroys session and removes conversation.

---

### [DESK-10] Swarm File Transfer Dashboard & In-Chat PieceMap Canvas (Apps.FileTransfer)
* **QMS Traceability**: `DEP-DESKTOP-MEDIA-METADATA-SANITIZATION-INGRESS` (allocates `SYS-MEDIA-METADATA-SANITIZATION-INGRESS`)
* **Detailed Design**: `DEC-DIRECT-CANVAS-BITFIELD`, `INV-DESKTOP-THREAD-DISCIPLINE`
* **Governing Specs**: `[STYLE-003]`, `[STYLE-005]`, `[STYLE-006]`, `[VIEW-001]`, `[VIEW-006]`, `[CB-001]`, `[CB-006]`, `[CB-008]`, `[VM-001]`, `[VM-002]`, `[VM-003]`, `[VM-004]`, `[VM-005]`, `[VM-006]`, `[VM-010]`, `[R3-002]`, `[R3-004]`, `[R3-005]`, `[R3-007]`, `[R3-012]`
* **Target Deliverables**:
  * Create: `Features/FileTransfer/Models/FileTransferTaskModel.cs`, `TransferBitfieldSnapshot.cs`
  * Create: `Features/FileTransfer/Services/IFileTransferStateService.cs` & `FileTransferStateService.cs`
  * Create: `Features/FileTransfer/Controls/PieceMapControl.axaml` & `PieceMapControl.axaml.cs` (direct `DrawingContext` bitfield rendering)
  * Create: `Features/FileTransfer/Views/FileTransferView.axaml` & `Features/FileTransfer/Views/FileTransferView.axaml.cs`
  * Create: `Features/FileTransfer/ViewModels/FileTransferViewModel.cs`, `TransferTaskItemViewModel.cs`
* **Acceptance Criteria**:
  * `PieceMapControl`: Direct graphical rendering of piece bitfields onto an Avalonia `DrawingContext` (zero individual visual element allocations), rendering 10,000+ pieces with $< 1\text{ ms}$ layout pass. Visual states: Missing (surface), Downloaded/Verified (accent), In-Flight (amber pulse). Reusable in full dashboard and in-chat transfer cards.
  * `FileTransferStateService`: Bridges `IFileTransferQueryService` and `DiskChunkAssembler`. Exposes active and completed transfers, sampled every $50\text{ ms}$, plus a `RelayOnly` routing preference toggle (suppressing direct/PEX dialing) and explicit user-consent confirmation for unlinked external transfer relays/pipes (`TrustedEndpointValidator`).
  * File storage containment: Zero-byte allocation upon transfer start, `.percolator-part` staging, and atomic rename upon verification completion. Enforces Win32 reserved name and Unicode Form C path sanitization.
* **Verification Gate**:
  * `dotnet test Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~FileTransfer"`
  * Verifies bitfield canvas rendering; drag-and-drop file staging; atomic rename on completion.

---

### [DESK-11] Timeline Cards & PluginSdk Integration (PluginSdk)
* **QMS Traceability**: `DEP-DESKTOP-SEGREGATION-ROLE` (Desktop presentation layer for plugin sinks)
* **Detailed Design**: `INV-DESKTOP-PRESENTATION-MODELS`, `INV-DESKTOP-THREAD-DISCIPLINE`
* **Governing Specs**: `[STYLE-002]`, `[STYLE-005]`, `[STYLE-006]`, `[VIEW-001]`, `[VIEW-003]`, `[CB-001]`, `[CB-003]`, `[VM-001]`, `[VM-002]`, `[VM-003]`, `[VM-004]`, `[VM-005]`, `[VM-006]`, `[VM-010]`, `[R3-002]`, `[R3-004]`, `[R3-005]`, `[R3-013]`
* **Target Deliverables**:
  * Create: `Features/Timeline/Models/TimelineCardModel.cs`, `TimelineActionModel.cs`
  * Create: `Features/Timeline/Services/ITimelineCardStateService.cs` & `TimelineCardStateService.cs`
  * Create: `Features/Timeline/Services/DesktopTimelinePostSink.cs` (implements `ITimelinePostSink`)
  * Create: `Features/Timeline/Services/DesktopPluginActionHandler.cs` (implements `IPluginActionHandler`)
  * Create: `Features/Timeline/Views/TimelineView.axaml` & `Features/Timeline/Views/TimelineView.axaml.cs`
  * Create: `Features/Timeline/ViewModels/TimelineViewModel.cs`, `TimelineCardViewModel.cs`
* **Acceptance Criteria**:
  * `TimelineCardStateService`: Concurrency-guarded state service managing interactive plugin cards.
  * Adapters for `PluginSdk`: `PublishCardAsync`, `UpdateCardStatusAsync`, `RemoveCardAsync`, and action click dispatching to target plugins.
  * `TimelineView`: Interactive card feed with metadata chips, dismiss gestures, and action buttons.
* **Verification Gate**:
  * `dotnet test Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj --filter "FullyQualifiedName~Timeline"`
  * Verifies card publishing, reactive status updates, and action dispatching.

---

### [DESK-12] Desktop System Integration, Native Notifications & Quick-Switcher (Ctrl+K)
* **QMS Traceability**: `DEP-DESKTOP-SESSION-LOCK-ZEROIZATION` (allocates `SYS-SESSION-LOCK-ZEROIZATION`), `DEP-DESKTOP-UNSOLICITED-CONSENT-GATE` (allocates `SYS-CONTACT-CONSENT-GATE`)
* **Detailed Design**: `DEC-PULL-BASED-CONSENT-STAGING`, `INV-DESKTOP-STEALTH-ACTIVATION-GATE`
* **Governing Specs**: `[STYLE-002]`, `[STYLE-005]`, `[STYLE-006]`, `[VIEW-001]`, `[VIEW-004]`, `[VIEW-009]`, `[CB-001]`, `[CB-004]`, `[CB-008]`, `[CB-009]`, `[VM-001]`, `[VM-002]`, `[VM-003]`, `[VM-005]`, `[VM-010]`, `[R3-004]`, `[R3-006]`
* **Target Deliverables**:
  * Create: `Features/Shell/Models/QuickSwitcherItemModel.cs`
  * Create: `Features/Shell/Views/QuickSwitcherDialog.axaml` & `Features/Shell/Views/QuickSwitcherDialog.axaml.cs`
  * Create: `Features/Shell/ViewModels/QuickSwitcherViewModel.cs`
  * Modify: `App.axaml` (system tray `TrayIcon` configuration)
  * Create: `Common/Services/PlatformNotificationBridge.cs` (`IPlatformNotificationBridge`)
* **Acceptance Criteria**:
  * Global Quick-Switcher (`Ctrl+K` / `Ctrl+P`): Centered modal Command Palette with fuzzy searching across Exchanges, 1:1 relayed channels, Group V2 channels, and quick commands (*"Add Connection"*, *"Lock Session"*). Selecting an item navigates immediately via `ShellNavigationStateService`.
  * System Tray Integration: Menu with *"Open Percolator"*, *"Lock Session (Stealth)"*, and *"Exit"*. Optional minimize-to-tray on window close.
  * Native Notifications: Cross-platform toasts (WinRT on Windows, D-Bus on Linux, Notification Center on macOS) and in-app banners. Strictly enforces inbound handshake silence: only messages in established chats fire toasts.
  * Window Geometry: Restores window bounds, position, and maximized state across sessions via `IShellWindowGeometryStore`.
* **Verification Gate**:
  * Pressing `Ctrl+K` opens Quick-Switcher; selecting item navigates shell; closing with tray active minimizes silently; inbound chat triggers notification while unsolicited handshake remains silent.

---

### [DESK-13] Headless UI & Comprehensive Verification Test Suite
* **QMS Traceability**: Software Item Verification (IEC 62304 Clause 5.7 / FDA 21 CFR 820.30(f))
* **Detailed Design**: Verifies `INV-DESKTOP-TWO-STAGE-HANDOFF`, `INV-DESKTOP-STEALTH-ACTIVATION-GATE`, `INV-DESKTOP-PRESENTATION-MODELS`, `INV-DESKTOP-STATEFUL-PROJECTIONS`, `INV-DESKTOP-THREAD-DISCIPLINE`, `DEC-DEBOUNCED-DROP-RELOAD`, `DEC-LRU-SESSION-SCOPES`, `DEC-DIRECT-CANVAS-BITFIELD`
* **Governing Specs**: `[VM-008]`, `[VM-010]`, `[VM-011]`, `[VM-012]`, `[VM-019]`, `[R3-009]`, `[CB-010]`
* **Target Deliverables**:
  * Enhance: `Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj`
  * Create: Comprehensive test suites across `VaultGateTests.cs`, `WindowHandoffTests.cs`, `RailNavigationTests.cs`, `ConversationStateTests.cs`, `PieceMapControlTests.cs`.
* **Acceptance Criteria**:
  * 100% automated test verification without `Task.Delay` or brittle interaction mocking (`[VM-010]`, `[VM-011]`).
  * End-to-end verification of Flows A, B, and C across in-memory fixtures.
* **Verification Gate**:
  * `dotnet test Percolator.Desktop.Tests/Percolator.Desktop.Tests.csproj` executes cleanly in $< 5\text{ seconds}$ with 100% passing tests and zero warnings.

---

## 5. Port-to-Adapter Realization Matrix

This matrix maps all infrastructure ports and desktop adapters across their owning chunks, ensuring zero architectural disconnects between domain, infrastructure, plugins, and UI.

| Interface / Port | Layer / Source | Concrete Realization / Adapter | Chunk |
| :--- | :--- | :--- | :--- |
| `IDatabaseUnlockCoordinator` | Application Ports | `SqlCipherDatabaseUnlockCoordinator` (Infrastructure) | Chunk 2 (`[DESK-02]`) |
| `IAuthenticatedSession` | Application Ports | `AuthenticatedSession` (Infrastructure) | Chunk 4 (`[DESK-04]`) |
| `IWindowHandoffCoordinator` | Desktop Windowing | `WindowHandoffCoordinator` | Chunk 4 (`[DESK-04]`) |
| `IShellNavigationStateService` | Desktop Navigation | `ShellNavigationStateService` | Chunk 5 (`[DESK-05]`) |
| `IRelayStateService` | Desktop Transports | `RelayStateService` | Chunk 5 (`[DESK-05]`) |
| `IInboundRequestStateService` | Desktop Transports | `InboundRequestStateService` | Chunk 5 (`[DESK-05]`) |
| `IConversationStateService` | Desktop Chats | `ConversationStateService` | Completed Foundation |
| `IPeerContactQueryService` | Application Delivery | `SqlPeerContactQueryService` (Infrastructure) | Completed Foundation |
| `IPendingHandshakeRepository`| Domain Delivery | `SqlitePendingHandshakeRepository` | Completed Foundation |
| `IEventPublisher` | PluginSdk Events | `InMemoryEventBus` (Infrastructure) | Completed Foundation |
| `IEventSubscriber` | PluginSdk Events | `InMemoryEventBus` (Infrastructure) | Completed Foundation |
| `IHostedService` (Outbox) | Infrastructure Transport | `OutboxDispatchHost` (Infrastructure) | Completed Foundation |
| `IConversationListQueryService`| Apps Chat | `SqlConversationListQueryService` (Infrastructure, Singleton) | Completed Foundation |
| `IContactRequestCoordinator` | Application Profiles | `ContactRequestCoordinator` | Completed Foundation |
| `IInboundConnectionWorkflow` | Application Connections | `InboundConnectionWorkflow` / `DesktopInboundConnectionWorkflow` | Completed Foundation |
| `IAppPayloadHandler` (Control) | PluginSdk | `HandshakeControlPayloadHandler` (Application) | Completed Foundation |
| `IOutboundConnectionWorkflow` | Application Connections | `OutboundConnectionWorkflow` | Completed Foundation |
| `IAnonymousGroupRelayClient` | Application Ports | `GrpcAnonymousGroupRelayClient` (Infrastructure) | Completed Foundation |
| `IPeerDeviceRegistrationStore` | Application Ports | `SqlitePeerDeviceRegistrationStore` (Infrastructure) | Completed Foundation |
| `IUploadFormClient` | Application Ports | `GrpcUploadFormClient` (Infrastructure) | Completed Foundation |
| `IRelayTransferCredentialClient` | Apps FileTransfer | `GrpcRelayTransferCredentialClient` (Infrastructure) | Completed Foundation |
| `IRelayAccountManagementClient` | Application Ports | `GrpcRelayAccountManagementClient` (Infrastructure) | Completed Foundation |
| `IGroupInvitationPort` | PluginSdk Groups | `GroupInvitationService` (Apps Chat) | Completed Foundation |
| `IGroupInvitationQueryService` | Apps Chat | `SqlGroupInvitationQueryService` (Infrastructure, Singleton) | Completed Foundation |
| `IGroupChannelWorkflow` | Application Groups | `GroupChannelWorkflow` / `DesktopGroupChannelWorkflow` | Completed Foundation |
| `IProfileCapabilitySender` | PluginSdk Profiles | `ChatService` (Apps Chat) | Completed Foundation |
| `IProfileSyncWorkflow` | Application Profiles | `ProfileSyncWorkflow` / `ProfileSyncEventListener` | Completed Foundation |
| `IChatDraftStateService` | Desktop Chats | `ChatDraftStateService` | Completed Foundation |
| `IChatService` | Apps Chat | `ChatService` | Completed Foundation |
| `IChatMessageQueryService` | Apps Chat | `SqlChatMessageQueryService` (Infrastructure) | Completed Foundation |
| `IFileTransferStateService` | Desktop FileTransfer| `FileTransferStateService` | Chunk 10 (`[DESK-10]`) |
| `IFileTransferQueryService` | Apps FileTransfer | `FileTransferQueryService` | Chunk 10 (`[DESK-10]`) |
| `ITransferSessionRepository` | Apps FileTransfer | `SqliteTransferSessionRepository` (Infrastructure)| Chunk 10 (`[DESK-10]`) |
| `IDesktopFileStorage` | Apps FileTransfer | `PortableDesktopFileStore` (Infrastructure) | Chunk 10 (`[DESK-10]`) |
| `ITimelineCardStateService` | Desktop Timeline | `TimelineCardStateService` | Chunk 11 (`[DESK-11]`) |
| `ITimelinePostSink` | PluginSdk | `DesktopTimelinePostSink` | Chunk 11 (`[DESK-11]`) |
| `IPluginActionHandler` | PluginSdk | `DesktopPluginActionHandlerDispatcher` | Chunk 11 (`[DESK-11]`) |
| `IPlatformNotificationBridge` | Desktop Common | `PlatformNotificationBridge` | Chunk 12 (`[DESK-12]`) |
| `IShellWindowGeometryStore` | Desktop Windowing | `VaultShellWindowGeometryStore` (Stage-2) | Chunk 12 (`[DESK-12]`) |
| `IDateTimeProvider` | Domain Common | `SystemDateTimeProvider` | Chunk 1 (`[DESK-01]`) |

---

## 6. Developer Tooling & Simulation Interoperability

Testing multi-peer network topologies, relays, and handshakes is handled by the standalone companion project **`Percolator.Simulator`** (see [`Percolator.Simulator/implementation-plan.md`](../Percolator.Simulator/implementation-plan.md)).

`Percolator.Desktop` contains **zero simulator code** or mock interceptors. To interoperate with the simulator during development, `Percolator.Desktop` supports a development configuration flag:
* `Development:AllowLocalhostPeers: true` (or `--allow-localhost` CLI argument).
* When set, loopback `127.0.0.1` targets are permitted as valid peer endpoints without triggering production WAN stealth security rejections.
