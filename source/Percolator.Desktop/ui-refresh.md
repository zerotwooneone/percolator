# Percolator.Desktop UI/UX Refresh Plan

Ordered ticket breakdown for the `Percolator.Desktop` UI/UX refresh. Each ticket is an
independently committable vertical slice with named contracts, files, and tests.

**Global constraints (apply to every ticket)**
- `[DESK-19]`: no blocking sync-over-async, no EF/ADO, no raw `Socket`/`TcpClient` in
  `Percolator.Desktop` — network work routes through `Application` ports invoked via
  `OffUiThread.RunAsync`.
- `[VM-010]` (architecture test): no `Task.Delay` in `Percolator.Desktop` — timers,
  debounce, and toast expiration must use framework primitives.
- `[VM-003]` (architecture test): ViewModels never inject `IServiceProvider` /
  `IServiceScopeFactory` / nullable-optional services, and `MainWindowViewModel` is
  root-resolved (`ValidateScopes = true`) — anything it ctor-injects must have zero
  scoped dependencies. Scoped work routes through singleton facades that own
  `IServiceScopeFactory` themselves (the `IInspectorActionService` /
  `DesktopInspectorActionService` pattern).
- `[INV-DESKTOP-PRESENTATION-MODELS]`: presentation models expose plain/observable
  properties; brushes map in the View via converters, never stored on models.
- XAML `{DynamicResource}` keys must resolve against real FluentAvalonia v2 tokens
  (see commit `092df022` — invented keys silently miss).
- **Avalonia 11.2.5 API reality** (verified against `~/.nuget/packages/avalonia/11.2.5`):
  `Window` has **no** `CanMinimize`/`CanMaximize` properties — only `CanResize`,
  `SystemDecorations`, `WindowState`. `CanResize="False"` suppresses maximize +
  resize grips on Windows; there is no public API to remove only the minimize button.

## Ticket ordering

| # | Ticket | Depends on | Why this order |
|---|---|---|---|
| UIR-01 | NerdGlyph TTF-verified audit | — | Every later ticket needs correct glyphs |
| UIR-02 | Left Rail geometry, selection pill, health-dot *binding* | UIR-01 | Pure XAML + model props; zero risk |
| UIR-03 | Shell chrome: chats header, Welcome actions, dead composer | — | Pure XAML/navigation glue |
| UIR-04 | Pending Requests as in-window main pane | — | Structural nav-state change (VM-003) |
| UIR-05 | Account Popover, Edit Profile modal, theme service | — | Biggest UI surface; owns theme |
| UIR-06 | Chat transcript: grouping, icon receipts, reaction icon | UIR-01 | Model + converter work |
| UIR-07 | Toast service + keyboard ergonomics | — | New session service, small surface |
| UIR-08 | Add Connection polish + consent-gated port scan | — | Largest item (2 new ports + VO) |
| UIR-09 | Exchange launch-selection persistence | — | Independent startup-storage slice |
| UIR-10 | Live relay-health telemetry | — | Data-source upgrade for UIR-02's dot; can land any time |

---

## [UIR-01] NerdGlyph Audit — TTF-Verified Codepoints

**Problem:** `NerdGlyph` values were guessed. Parsed against the bundled
`Assets/Fonts/FiraCodeNerdFontMono-Regular.ttf` cmap (fontTools, 2026-12-27) —
six existing entries render unrelated glyphs.

### Verified corrections (existing enum)

| Member | Current | Actually renders | Fix | Verified glyph name |
|---|---|---|---|---|
| `Shield` | `0xF04C5` | `md-speedometer` | `0xF0498` | `md-shield` |
| `Server` | `0xF0493` | `md-cog` | `0xF048B` | `md-server` |
| `RadioTower` | `0xF000F` | `md-account_multiple_outline` | `0xF043B` | `md-radio_tower` |
| `Terminal` | `0xF04F8` | `md-tangram` | `0xF018D` | `md-console` |
| `Swarm` | `0xF00D0` | `md-border_style` | `0xF1E0` | `fa-share_nodes` |
| `RelayedRoute` | `0xF50F` | `oct-share_android` | `0xF0469` | `md-router_wireless` |

Verified-correct as-is: `Key`(0xF0306 md-key), `Lock`(0xF033E md-lock),
`Unlock`(0xF033F md-lock_open), `Check`(0xF012C md-check), `Wifi`/`WifiOff`,
`CloudLock`, `Database`, `DirectRoute`(md-resistor_nodes), `MeshNetwork`(fa-network_wired),
`Latency`(md-chart_bar), `TreeRouting`(md-graph_outline), `Circle`(md-checkbox_blank_circle).

### Verified additions (consumed by UIR-04/05/06)

| New member | Codepoint | Verified glyph name | Use |
|---|---|---|---|
| `Inbox` | `0xF1274` | `md-inbox_outline` | Pending-requests empty state (UIR-04) |
| `AddReaction` | `0xF136D` | `md-sticker_plus_outline` | Message add-reaction button (UIR-06) |
| `ClockOutline` | `0xF0150` | `md-clock_outline` | Pending/Sending receipt (UIR-06) |
| `CheckAll` | `0xF012D` | `md-check_all` | Delivered/Read receipt (UIR-06) |
| `AlertCircleOutline` | `0xF05D6` | `md-alert_circle_outline` | Failed receipt (UIR-06) |
| `ThemeLightDark` | `0xF050E` | `md-theme_light_dark` | Theme selector (UIR-05) |
| `AccountSwitch` | `0xF0019` | `md-account_switch` | Switch persona (UIR-05) |
| `AccountEdit` | `0xF06BC` | `md-account_edit` | Edit Profile action (UIR-05) |
| `ShareVariant` | `0xF0497` | `md-share_variant` | Share My Invitation (UIR-05) |
| `Logout` | `0xF0343` | `md-logout` | Lock Session (UIR-05) |
| `Magnify` | `0xF0349` | `md-magnify` | Quick Switcher trigger (UIR-03) |

**Convention:** annotate each enum member with `// md-<name>` or `// fa-<name>` so the
next audit is a comment diff, not a font parse.

**Tests:** none — codepoint correctness is visual; the comment convention is the guard.

---

## [UIR-02] Left Rail Geometry, Selection Pill & Health-Dot Binding

(`TransportsSidebarView.axaml`, `TransportsSidebarViewModel.cs`, `RelayChannelModel.cs`,
new `Common/Converters/RelayStatusToBrushConverter.cs`)

**Scope** — merges original §1 and §7:
- Uniform `44×44` hit target (`40×40` surface) on every rail item — relay tiles, folder
  headers, Add Connection, Pending Requests, Persona Avatar.
- Horizontal divider between scrollable relay list and the bottom utility cluster.
- Remove rectangular chrome around the Persona Avatar (circular avatar + hover ring only).
- Keep Add Connection (`+`) and Pending Requests (with unread badge) as separate buttons;
  align `+` affordance with Welcome copy (UIR-03).
- **Selection pill**: Discord-style left-edge indicator on the active relay tile.
- **Health dot**: the dot is currently **hardcoded** `SystemFillColorSuccessBrush` —
  bind it to `RelayChannelModel.Status`.

**⚠️ Semantics caveat:** `Status` today reflects **persisted binding state**, not live
health — `RelayStateService` maps `RelayBindingStatus.Active => Connected` from SQLite
and `UpdateRelayStatus(...)` has **zero production callers**. This ticket wires the
binding honestly (dot = registered/enabled status); **UIR-10** makes it live. Do not
claim "live health" in this ticket's UI or commit message.

**Contracts:**
- `RelayChannelModel.IsSelected` (`[ObservableProperty]`). `TransportsSidebarViewModel`
  owns `_selectedRelay` in `OnSelectedRelayChanged` — set `old.IsSelected=false`,
  `new.IsSelected=true` there. Pill: `4px` rounded `Border` docked left inside the tile
  `Grid`, `IsVisible="{Binding IsSelected}"`, fill `AccentFillColorDefaultBrush`.
- `Common/Converters/RelayStatusToBrushConverter` (`IValueConverter`):
  `Connected`→`SystemFillColorSuccessBrush`; `Connecting`/`Reconnecting`→`SystemFillColorCautionBrush`;
  `Failed`→`SystemFillColorCriticalBrush`; `Disconnected`→`TextFillColorDisabledBrush`.

**Tests:** `TransportsSidebarViewModelTests` — `SelectRelay` marks the tile `IsSelected`
and clears the previous one. Converter unit test on the four status mappings.

---

## [UIR-03] Shell Chrome: Chats Header, Welcome Actions, Dead Composer

(`ChatsSidebarView.axaml`, `ChatsSidebarViewModel.cs`, `MainWindow.axaml`,
`MainWindowViewModel.cs`)

**Decided bindings (no open questions):**
- **Chats header**: the banner binds `ChatsSidebarViewModel.HeaderTitle` — `"Percolator"`
  at `UpdateHeaderTitle` when `LeftRailTarget.NoneTarget`, relay `DisplayName` when a
  relay is selected. Implementation: in `ChatsSidebarView.axaml`'s header `Border`,
  show the `HeaderTitle` `TextBlock` only when `HasSelectedRelay`; show the
  **Search / Jump… (Ctrl+K)** button (`NerdGlyph.Magnify`) when `!HasSelectedRelay`.
  Keep `HeaderTitle` unchanged — no VM logic change, one `HasSelectedRelay` fork in XAML.
- **Quick-Switcher trigger binding (pinned):** `Ctrl+K`/`Ctrl+P` are `KeyBinding`s on
  `MainWindow.axaml` → `MainWindowViewModel.OpenQuickSwitcherCommand` (no
  `HotkeyManager` exists). From inside `ChatsSidebarView` (whose `DataContext` is
  `ChatsSidebarViewModel`), bind:
  `Command="{Binding $parent[Window].((vm:MainWindowViewModel)DataContext).OpenQuickSwitcherCommand}"`
  — zero VM plumbing required.
- **Welcome buttons**: `MainWindowViewModel` gains two forwarding commands —
  `OpenAddConnectionCommand` and `OpenAddRelayCommand` — that delegate to
  `TransportsSidebar.OpenAddConnectionAsync` (same dialog, correct tab preselected or
  the neutral tab if no tab-parameter exists; do not add dialog-tab plumbing in this
  ticket). The Welcome `StackPanel` gets **Add Relay** + **Connect to Peer** `Button`s.
- **Dead composer**: the disabled `"Select a conversation to start messaging"` bar —
  remove the placeholder `Border` entirely (it shares the `CurrentChat == null` branch
  with Welcome; the row's content was a placeholder by definition).

**Tests:** `MainWindowViewModelTests` — forwarding commands reach
`TransportsSidebar`'s open-add-connection path. `ChatsSidebarViewModelTests` — header
state unchanged (still asserts `HeaderTitle` per rail target).

---

## [UIR-04] Pending Requests as In-Window Main Pane

(`IShellNavigationStateService`, `ShellNavigationStateService`, `MainWindowViewModel`,
`MainWindow.axaml`, `PendingRequestsPanelViewModel`, `TransportsSidebarViewModel`,
new `Features/Transports/Services/IPendingRequestActionService.cs` +
`PendingRequestActionService.cs`)

### The `[VM-003]` / captive-scope problem (decided)

`PendingRequestsPanelViewModel` currently ctor-injects **scoped** `IRelayLinkWorkflow`
and `IRelayDirectory` (note: `IConversationListQueryService` is actually **Singleton** —
`DesktopSessionServiceCollectionExtensions:69`; keeping it behind the facade anyway
keeps all data access uniform) — and `MainWindowViewModel` is root-resolved. Injecting
the panel VM into `MainWindowViewModel` would throw a captive-scope exception;
reaching for `IServiceProvider`/`IServiceScopeFactory` inside a VM fails `[VM-003]`
outright.

**Fix — facade extraction (the `DesktopInspectorActionService` pattern):**
- New singleton `IPendingRequestActionService` (+ impl owning `IServiceScopeFactory`)
  hosting every relay-link/query call the panel makes today (accept/decline →
  `IRelayLinkWorkflow`/`IRelayDirectory`/`IConversationListQueryService`). The
  facade's methods take `personaId` explicitly (no ambient persona state inside).
- `PendingRequestsPanelViewModel` ctor drops `IDialogContext<PublicIdentityId>`,
  `IRelayLinkWorkflow`, `IRelayDirectory`, `IConversationListQueryService`; gains
  `IPendingRequestActionService` + `ICurrentPersonaService`. Persona resolution:
  `_currentPersona.CurrentPersona?.IdentityId` + a `CurrentPersonaChanged` subscription
  (`.AddTo(ref Bag)` — same pattern as the sidebar). It then has **zero scoped
  dependencies** and is ctor-injectable into `MainWindowViewModel`.
- **Update `DesktopContainerAndViewSmokeTests`**: it constructs the panel VM with a fake
  `IDialogContext` via `ActivatorUtilities.CreateInstance` — switch to resolving it
  directly from the DI container (which now works without a dialog context).
- `MainWindowViewModel`: ctor-inject `PendingRequestsPanelViewModel PendingRequests`
  (eager, matching how `TransportsSidebar`/`ChatsSidebar`/`Inspector` are already
  injected — no lazy resolution needed once the VM is scope-free).

### Pane switching contract
- `IShellNavigationStateService` gains:
  `ReadOnlyReactiveProperty<MainPaneKind> ActiveMainPane` +
  `void OpenPendingRequests()`. `enum MainPaneKind { Conversation, PendingRequests }`
  in `Common/Navigation`.
  - `SelectConversation(channelId)` → `ActiveMainPane = Conversation`.
  - `OpenPendingRequests()` → `ActiveMainPane = PendingRequests` **and**
    `SelectedConversationId = null` (so `CurrentChat` becomes null in the same pass).
  - Persona-switch (`CurrentPersonaChanged` in `MainWindowViewModel`) resets pane to
    `Conversation` alongside the existing `CurrentChat = null`.
- `TransportsSidebarViewModel.OpenPendingRequestsAsync` →
  `_navigationService.OpenPendingRequests()` (delete `ShowDialogAsync` call).
- `MainWindow.axaml` row 1: `PendingRequestsPanelView` (existing UserControl,
  `DataContext="{Binding PendingRequests}"`) visible when `IsPendingRequestsVisible`;
  `ChatView` when `CurrentChat != null`; Welcome otherwise.
- **Delete:** `PendingRequestsPanelWindow.axaml(.cs)`, its `[DialogFor]` attribute
  mapping, and the `PendingRequestsPanelViewModel` dialog registration.

**Tests:** navigation service — rail open → `PendingRequests`; `SelectConversation` →
`Conversation`; persona switch → `Conversation`. Panel VM tests — accept/decline route
through the facade with the current persona's id (facade mocked).

---

## [UIR-05] Account Popover, Edit Profile Modal & Theme Service

(`TransportsSidebarView.axaml`, `PersonaProfileDrawerWindow.axaml`,
new `Common/Services/IThemeService.cs` + `AvaloniaThemeService.cs`,
new `Features/Transports/ViewModels/AccountPopoverViewModel.cs`,
`MainWindow.axaml(.cs)`, `VaultSettingKeys`)

### Theme service (owns §3's removal of the header `ThemeComboBox`)
- New session-singleton **`IThemeService`**: `enum AppTheme { Dark, Light, HighContrast }`;
  `ReadOnlyReactiveProperty<AppTheme> Current`; `Task SetThemeAsync(AppTheme, ct)`.
- `AvaloniaThemeService`: sets `Application.Current.RequestedThemeVariant`
  (`FluentAvaloniaTheme.HighContrastTheme` for HC — same map as today's code-behind),
  then persists via `IDesktopSettingsRepository.SetAppSettingAsync` — the persist call
  is awaited but its failure is logged, not thrown (theme switching must never block on
  storage).
- `VaultSettingKeys.Theme = "Shell.Theme"` in `IVaultSettingsStore.cs`. Restore during
  `TransitionToMainShellAsync`/shell activation: `GetAppSettingAsync` → `Enum.TryParse`
  → apply; unknown/missing → `Dark`.
- Delete `ThemeComboBox` + `ThemeComboBox_OnSelectionChanged`/`SyncThemeComboBox`.

### Anchored Account Popover — **dedicated `AccountPopoverViewModel`** (decided)
- `Flyout` anchored to the bottom-left avatar (`Placement="Top"`, light-dismiss).
  A dedicated VM (injected into `TransportsSidebarViewModel`, exposed as
  `AccountPopover` property) holds: persona summary card (circular avatar, name, bio);
  **Share My Invitation** / **Edit Profile…** / **Lock Session** (`Ctrl+Shift+L`
  existing command); **Theme** selector bound to `IThemeService.Current` +
  `SetThemeAsync`; **Switch Persona** list when >1 persona — moves the existing rail
  switcher into the flyout, deleting the separate rail button.
- Deps: `IThemeService`, `ICurrentPersonaService`, persona directory, invitation
  launcher — all singletons/session services; no scoped deps.

### Edit Profile modal (`PersonaProfileDrawerWindow`)
- Explicit labels above Display Name / Status-Bio; circular avatar preview clip.
- Bottom-right footer: **Cancel** + **Save Profile**; **Share My Invitation** moves to
  the popover.
- Remove duplicate in-window `Persona Profile` heading.
- **Chrome (11.2.5-verified):** `CanResize="False"` on non-resizable modals (suppresses
  maximize + grips). `CanMinimize`/`CanMaximize` **do not exist** in Avalonia 11.2.5 —
  do not use them. `SystemDecorations="BorderOnly"` removes *all* buttons including
  close — only if the dialog provides its own Cancel path; default is `CanResize="False"`
  alone.

**Tests:** `AvaloniaThemeService` — `SetThemeAsync` sets the variant + writes the key;
restore maps stored name → variant (repository mocked). `AccountPopoverViewModel` —
theme selection round-trips through `IThemeService`.

---

## [UIR-06] Chat Transcript: Message Grouping & Icon Receipts

(`ChatMessageModel.cs`, `ChatMessageViewModel.cs`, `ChatViewModel.cs`,
`ChatView.axaml`, new `Common/Converters/DeliveryStatusConverters.cs`)

### Message grouping (5-minute window) — recompute, don't freeze
- `ChatMessageModel.ShowAuthorHeader` is **`[ObservableProperty]`** — *not* ctor-frozen.
  Rationale: `OnMessagesLoaded` mutates in place (`IsTombstone = true` on deletes,
  eviction) — a get-only flag computed at construction goes stale when message *n−1*
  tombstones and *n* must grow a header.
- Single recompute pass at the **end** of every `OnMessagesLoaded`:
  `msgs[i].ShowAuthorHeader = !(i > 0 && SameAuthor(msgs[i-1], msgs[i]) &&
  SameDirection && Gap <= 5min && !prev.IsTombstone)` — evaluates `true` for `i == 0`,
  so `IsContinuation` is exactly `!ShowAuthorHeader`: add
  `[NotifyPropertyChangedFor(nameof(IsContinuation))]` on `ShowAuthorHeader` and a
  get-only `IsContinuation => !ShowAuthorHeader` — no second mutable property.
- XAML: author-name `TextBlock` + `PeerAvatar` get `IsVisible="{Binding
  ShowAuthorHeader}"`; continuation rows get the tightened top margin via `IsContinuation`.

### Icon-only delivery receipts — with honest scope note
- `DeliveryStatusToGlyphConverter`: `Sending`→`ClockOutline`, `Sent`→`Check`,
  `Delivered`/`Read`→`CheckAll`, `Failed`→`AlertCircleOutline`.
- `DeliveryStatusToBrushConverter`: `Sending`/`Sent`/`Delivered`→
  `TextFillColorSecondaryBrush`, `Read`→`AccentFillColorDefaultBrush`,
  `Failed`→`SystemFillColorCriticalBrush`.
- Replace `<TextBlock Text="{Binding DeliveryStatus}">` with `NerdIcon` +
  `ToolTip.Tip="{Binding DeliveryStatus}"` (word retained for accessibility).
- **⚠️ Forward-wired, not live:** `ChatViewModel` only ever assigns `Sent`,
  `Delivered`, `Read` — `Sending`/`Failed` are **never populated** today (no outbox
  projection into `ChatMessageReadModel`). The converters cover all five cases so the
  icons are correct *when* outbox projection lands, but this ticket does **not** add
  projection — `Sending`/`Failed` UI is dead-reachable only via test fixtures. Logged
  here so nobody expects pending/failed icons to appear.

### Reaction button
- `<Button Content="😀">` → `NerdIcon GlyphType="AddReaction"` (`md-sticker_plus_outline`).

**Tests:** grouping — consecutive same-author ≤5min → second `ShowAuthorHeader=false`;
author/direction change or >5min or prev-tombstone → `true`; deleting message *n−1* →
*n* gains header on next `OnMessagesLoaded`. Converter glyph/brush maps all five.

---

## [UIR-07] Toast Service & Keyboard Ergonomics

(new `Common/Services/IToastService.cs` + `AvaloniaToastService.cs`,
dialog code-behinds, `DesktopSessionServiceCollectionExtensions`)

### Toast infrastructure (no `Task.Delay` — `VM-010` safe)
- `WindowNotificationManager` already exists inside `PlatformNotificationBridge` —
  mirror its lazy-resolution (resolve `MainWindow`, `Position="BottomRight"`,
  `MaxItems=3`).
- `IToastService.Show(string message, ToastKind kind)` →
  `manager.Show(new Notification(title, message, type, expiration: TimeSpan.FromSeconds(4)))`
  — the manager's built-in expiration handles dismiss; no timer code exists anywhere.
- Session-singleton beside `IClipboardService`; call sites: Share Invitation copy,
  Edit Profile save, offline-relay queued send.
- `PlatformNotificationBridge` stays the *message-notification* path (also dispatches
  OS toasts when unfocused); `IToastService` is *in-app UI feedback* only — do not merge.

### Keyboard ergonomics
- Auto-focus primary input on `AttachedToVisualTree` in `AddConnectionDialog`,
  Quick Switcher, Vault Unlock, Edit Profile.
- `Enter` submits / `Esc` dismisses every modal and the popover.
- Chat composer keeps `Enter`=send / `Shift+Enter`=newline.

**Tests:** `IToastService.Show` resolves the manager once and forwards a `Notification`
(mock window lifetime); no timing assertions.

---

## [UIR-08] Add Connection Polish + Consent-Gated Canonical Port Scan

(`AddConnectionDialogViewModel.cs`, `AddConnectionDialog.axaml`,
new `Percolator.Domain/Delivery/ValueObjects/RelayHost.cs`,
new `Percolator.Application/Delivery/Ports/IRelayPortProbe.cs` +
`IRelayEndpointScanWorkflow.cs`,
new `Percolator.Infrastructure/Transport/TcpRelayPortProbe.cs`,
new `Percolator.Application/Delivery/RelayEndpointScanWorkflow.cs`,
`DesktopSessionServiceCollectionExtensions`,
`InfrastructureServiceCollectionExtensions`)

### Copy & chrome
- *"establish an encrypted relayed connection"*; placeholder `percolator://invite/...`;
  remove the `percolator://` prefix pill; standard bottom-right footer; submit disabled
  while invalid.

### `RelayHost` VO (IPv6-safe — primitive-obsession fix)
- `Percolator.Domain.Delivery.ValueObjects.RelayHost` — `Create(string)` validates via
  `Uri.CheckHostName` (accepts DNS/IPv4/IPv6, rejects empty and port-suffixed input);
  strips `[ ]` from bracketed IPv6 for storage, `ToString()` re-brackets when needed.
  No conversion operators (per Lens-2) — construction via `Create`, access via named
  properties.
- **Portless detection is not "no `:`"** — `RelayEndpointInput` that fails
  `RelayEndpoint.Create` **and** succeeds `RelayHost.Create` → scan prompt. Bare IPv6
  literals (`::1`) are rejected by `RelayEndpoint.Create`'s `LastIndexOf(':')` parse
  but are valid `RelayHost`s → they get the prompt instead of a bogus error.
- **Strip the optional scheme before `RelayHost.Create`**: `percolator://10.0.217.7`
  (scheme, no port) must hit the same scan prompt as `10.0.217.7`. The existing
  `OnRelayEndpointInputChanged` already strips `percolator://` on set — the scan path
  must apply the same strip defensively before `RelayHost.Create` so pasted values
  can't bypass the check through any code path that skips the property setter.

### Two-phase scan (TCP pre-filter → PoP verify)
- **Phase A — `IRelayPortProbe`** (Application `Delivery/Ports`; impl
  `TcpRelayPortProbe` in `Percolator.Infrastructure/Transport`, registered singleton
  beside `GrpcRelayMailboxProvisioner`): `Task<bool> IsOpenAsync(RelayHost host,
  int port, CancellationToken ct)` — async `TcpClient.ConnectAsync` pre-filter, ~300ms
  per-port linked CTS. **Why:** calling `ProbeRelayIdentityAsync` across 100 ports
  stands up 100 `GrpcChannel`/`HttpClient`/TLS handshakes against closed ports — the
  TCP pre-filter cuts Phase B to only ports that accept connections (typically ≤1–2).
- **Phase B — `IRelayEndpointScanWorkflow`** (Application `Delivery`; impl
  `RelayEndpointScanWorkflow`):
  ```csharp
  Task<DomainResult<RelayEndpoint>> ScanAsync(
      RelayHost host,
      PortRange range,                     // PortRange.DefaultDynamicRange (5100–5199)
      IProgress<RelayScanProgress> progress,
      CancellationToken ct);
  public sealed record RelayScanProgress(int PortsProbed, int PortsTotal, int? OpenPort, int? VerifiedPort);
  ```
  Probe `5100` first, then `5101–5199`, `SemaphoreSlim(16)` batches, per-port closed-
  fast swallow; Phase B calls `IRelayMailboxProvisioner.ProbeRelayIdentityAsync` on
  each open port — first verified PoP wins → cancel siblings; all-open-ports-rejected
  or all-closed → `NO_RELAY_FOUND` failure. `ct` honored at every await.
- **DI:** `TcpRelayPortProbe` singleton (Infrastructure); `IRelayEndpointScanWorkflow`
  scoped beside `IRelayLinkWorkflow` (session container).
- **VM state machine** (`AddConnectionDialogViewModel`): `Editing → ScanPrompt →
  Scanning → Resolved | NotFound`. Properties: `IsScanPromptVisible`, `IsScanning`,
  `ScanProgressText` (`"Probing 10.0.217.7 — port 5123 (23/100)"`),
  `DiscoveredEndpointText`. Commands: `ConfirmScan` (`OffUiThread.RunAsync` + `_scanCts`),
  `EnterPortManually` (dismiss), `CancelScan` (`_scanCts.Cancel()`). Success →
  `RelayEndpointInput = "{host}:{port}"` → **existing** `SubmitRelayConnectionAsync`
  flow — the scan never bypasses TOFU PoP + cross-relay confirm.
- `IProgress<RelayScanProgress>` marshals via captured sync context — no dispatcher code.

**Tests (`Percolator.Application.Tests`):** fake `IRelayPortProbe`/`IRelayMailboxProvisioner` —
(a) `5100` open+verified → returns `5100`; (b) only `5144` verified → found; (c) TCP-open
but PoP-fails on all → `NO_RELAY_FOUND`; (d) cancellation mid-batch exits promptly;
(e) per-port TCP exceptions don't abort (fault tolerance). VM — `::1` input → prompt
(not error); portless DNS input → prompt; `CancelScan` → `Editing`. `RelayHost` VO tests —
`CheckHostName` matrix incl. `[::1]`, `::1`, `relay.example.com`, `10.0.0.1`, rejects
`host:5100`/empty/whitespace.

---

## [UIR-09] Exchange Launch-Selection Persistence

(`IdentityGateViewModel.cs`, `VaultUnlockViewModel.cs`, `VaultSettingKeys`,
`IExchangeDirectory`)

**The trap (verified):** `IdentityLaunchSettings` is keyed by `PublicIdentityId` —
"personas and relay hosts share one table", so exchange tiles have rows.
`PersistAutoStartAsync` iterates `GetAllAsync()` and forces `AutoStart=false` on every
non-target row — storing exchange selection there is **already being clobbered today**.

**Contract — vault-global app-setting, not a row field:**
- `VaultSettingKeys.SelectedExchangeIds = "Gate.SelectedExchangeIdentityIds"` — JSON
  `Guid[]` via `IDesktopSettingsRepository.SetAppSettingAsync`.
- `IdentityGateViewModel`: persist on **Launch**
  (`_exchangeList.Where(IsSelectedForLaunch).Select(IdentityId.Value)`); restore
  `IsSelectedForLaunch` in `BuildExchangeTile` from the persisted set (stale ids ignored).
- `VaultUnlockViewModel.TryAutoStartLaunchAsync`: after resolving the auto-start
  persona, read the key → resolve via `IExchangeDirectory` (`IsSelfHosted` only) →
  `IPortReservationService` port leases → `ExchangeLaunchDescriptor[]` into
  `TransitionToMainShellAsync` (replaces `Array.Empty<ExchangeLaunchDescriptor>()`).
  Unresolvable conflict → `TransitionToGateAsync` fallback.

**Tests:** restore from JSON key; stale id skipped; auto-start yields descriptors;
`PersistAutoStartAsync` leaves the app-setting untouched (regression).

---

## [UIR-10] Live Relay-Health Telemetry

(new `Percolator.Application/Delivery/Events/RelayConnectionStatusChangedEvent.cs`,
`DrainScheduler.cs` / drain layer, `RelayStateService.cs`)

**Gap (verified):** `RelayStateService.UpdateRelayStatus` exists with **zero production
callers** — rail `Status` is purely the SQLite `RelayBindingStatus` mapping. This ticket
makes UIR-02's dot actually live.

**Contract:**
- `public enum MailboxConnectionStatus { Disconnected, Connecting, Connected,
  Reconnecting, Failed }` — defined in **`Percolator.Application.Delivery`** (Application
  cannot reference Desktop's `Features/Transports/Models.RelayConnectionStatus`; map
  1:1 at the `RelayStateService` boundary).
- `public sealed record RelayConnectionStatusChangedEvent(PublicIdentityId RelayIdentityId,
  PublicIdentityId OwnerIdentityId, MailboxConnectionStatus Status, int LatencyMs)` —
  published via `IEventPublisher` (PluginSdk.Events, same bus as
  `ChannelPayloadAppendedEvent`).
- **Emit points in `DrainScheduler`/`MailboxDrainService`:** stream-open success →
  `Connected` (+ measured latency); re-queue/backoff → `Reconnecting`; supervisor
  fault (line ~462) → `Failed`; teardown (line ~529) → `Disconnected`.
- **Subscribe (cross-persona guard + UI marshal):** `RelayStateService` ctor —
  `IEventSubscriber.ObserveEvent<RelayConnectionStatusChangedEvent>()
    .ObserveOnCurrentSynchronizationContext()               // INPC on UI thread
    .Subscribe(e => { if (e.OwnerIdentityId != _activePersonaId) return;
                      UpdateRelayStatus(e.RelayIdentityId, MapStatus(e.Status), e.LatencyMs); })
    .AddTo(ref _eventBag)`
  — `_activePersonaId` already exists (`RelayStateService.cs:52`, maintained via
  `CurrentPersonaChanged`); the filter stops a second launched persona's disconnect/
  reconnect on the same relay from overwriting the active persona's dot.

**Tests:** fake publisher → `RelayStateService` reflects `Connected`/`Failed` on event;
`DrainScheduler` fault path emits `Failed` (assert via captured publish, not timing).

---

## Refinement Status Gate

- [x] Lens 1: Scope & Feature Slice Framing — flat list decomposed into 10 ordered
      vertical tickets; telemetry split from binding (UIR-02 vs UIR-10).
- [x] Lens 2: Onion Architecture & Primitive Obsession — `RelayHost` VO (IPv6-safe);
      `PortRange` VO reused; `MainPaneKind`/`AppTheme`/`MailboxConnectionStatus` enums;
      facade extraction keeps VM ctors scope-free (`VM-003`); no new naked primitives.
- [x] Lens 3: Threat Modeling & Security Posture — consent-gated scan; TCP pre-filter
      then `GetRelayIdentity` PoP (fail-closed); scan feeds the existing link flow —
      no verification bypass; telemetry events carry no message content.
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design — state-transition and mapping
      assertions with fakes for probe/provisioner/settings; fault-tolerance cases for
      per-port failures; no timing or invocation-count assertions.
- [x] Lens 5: Cross-Layer Infrastructure Alignment — `TcpRelayPortProbe` added in
      `Infrastructure/Transport` beside `GrpcRelayMailboxProvisioner`; reuses
      `WindowNotificationManager`, `VaultSettingKeys` KV, `IEventPublisher` bus;
      Avalonia 11.2.5 API surface verified (no `CanMinimize`/`CanMaximize`).
- **Implementation Gate: UNLOCKED** (approved 2026-12-27)
