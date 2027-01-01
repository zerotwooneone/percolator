# UI/UX improvement plan — Desktop shell

User-reported polish items for the Avalonia desktop shell: chat header chrome,
chat-list semantics, disappearing-timer defaults, unified conversation list,
sidebar collapse gesture, and a group-avatar staleness bug. Each item lists
current state (file:line), the change, implementation notes, and verification.

Decisions already taken with the user:

- **Invite placeholders** cover **outbound pending only** (we used the peer's
  invite). Inbound requests stay quarantined in the Pending Requests panel;
  group member invites stay roster-only.
- **Disappearing timer**: `"none"` stays valid in the **protocol** (remote
  peers may set it); Desktop simply never offers it. New Desktop-created
  channels get an explicit `2_419_200` write; channels that are `null` in
  data display honestly (unselected combo, hidden pill) — never as "4w".
- **Unified list ordering**: recency + pin (pinned rows on top, both buckets
  sorted by `LastActivityUtc` desc); manual drag ordering is dropped.
- **Relay toggle**: clicking the already-selected relay toggles the chats
  sidebar; clicking a different relay while collapsed selects it and expands.

---

## UI-1 — Chat header: title/avatar must not open the inspector

**Current:** `Features/Chats/Views/ChatView.axaml:59-81` wraps the avatar +
`ConversationTitle` in `Button.header-peer-pill` → `OpenInspectorCommand`,
with a "⌄" affordance (lines 76-79) and hover styles (lines 18-27). A separate
info toggle already exists at lines 144-150 (`ToggleInspectorCommand`,
`ContactInfo` icon), plus `Ctrl+I` (`MainWindow.axaml:21`) and the sidebar
context menu "Contact Info"/"Group Info".

**Change:**

- Replace the `Button.header-peer-pill` with plain content (`StackPanel`):
  keep `PeerAvatar` + title `TextBlock`; delete the "⌄" glyph, the
  `Command`/`ToolTip`, and the `header-peer-pill` styles (lines 18-27).
- Keep `ChatViewModel.OpenInspector`/`OpenInspectorCommand` — still used by
  `OnComposerReviewSafetyNumber` (`ChatViewModel.cs:421`) and line ~460.

**Verify:** clicking name/avatar does nothing; info button, `Ctrl+I`, and the
context-menu path still open/toggle the inspector.

---

## UI-2 — Remove the "Relayed" route pill

**Current:** `ChatView.axaml:88-93` renders `RouteBadgeText` inside
`Border.route-badge` (style at 28-34). `ChatViewModel.RouteBadgeText`
(`ChatViewModel.cs:211`) can only ever be "Relayed" — `ConversationRouteType`
is a single-member enum (`ConversationSummaryModel.cs:14-17`), so the pill is
pure noise.

**Change:**

- Delete the badge `Border` + `route-badge` style from `ChatView.axaml`.
- Delete `RouteBadgeText`, the `_routeType` field, `RouteType` setter usage in
  `UpdateConversationMetadata` (~line 866), and
  `OnPropertyChanged(nameof(RouteBadgeText))` (line 872).
- Optional cleanup (recommended while touching it): remove
  `ConversationRouteType` entirely — `ConversationSummaryModel.RouteType`, its
  ctor arg, and the `ConversationRouteType.Relayed` sites in
  `ConversationStateService.cs` (lines 467, 675, 737, 773), `ChatViewModel.cs`
  (136), plus test refs (`ChatComposerViewModelTests.cs:223` and ~5 other
  files under `Percolator.Desktop.Tests`). `PeerPresenceStatus.Relayed`
  (presence-dot color) is unrelated — leave it.
- The inspector's **relay-name pill** (`ProfileInspectorView.axaml:218-222`,
  `Group.RelayDisplayName`) is different — it identifies *which* relay hosts
  the group. Keep it.

**Verify:** header shows name, timer indicator, introduce + info buttons only.
Build clean if the enum is fully removed.

---

## UI-3 — Outbound-invite placeholder rows (persisted channel + pending badge)

**Current state:**

- `AddConnectionDialogViewModel.cs:295-302` stages a volatile pending row via
  `ConversationStateService.StagePendingOutbound` (`ConversationId = null`,
  `IsPendingOutbound = true`) **only** when the outbound workflow returns
  `PendingOffline` — i.e., the prekey-bundle fetch failed and the handshake
  was never sent. Nothing is persisted: `OutboundConnectionWorkflow.
  ConnectAsync` returns at lines 139-167, *before*
  `PeerContact.CreateOutboundRequest` / `DirectChannel` creation (steps 7-8,
  lines 185-222). The row vanishes on restart and there is no retry.
- Persisted `DirectChannelStatus.PendingAcceptance` channels (handshake
  actually sent) do appear via `GetConversationsAsync` but render as a bare
  row — no "Pending" pill (`ChatsSidebarView.axaml:147` binds
  `IsPendingOutbound`), empty snippet.
- `DirectChannelCreatedEvent` is `[MapFromDomainEvent]`-backed but **nothing
  dispatches it on this path**: `OutboundConnectionWorkflow` does not inject
  `IEventPublisher`, and `SqliteChannelRepository.SaveDirectAsync` does not
  drain `channel.DomainEvents` — there is no "reload for free".

**Change — the persisted `PendingAcceptance` channel is the only row:**

1. **`OutboundConnectionWorkflow`:** inject `IEventPublisher`; extract
   `PersistOutboundIntentAsync` (steps 7-8 — `PeerContact.CreateOutboundRequest`
   + `DirectChannel.Create` `PendingAcceptance` at the deterministic
   `ChannelId.DeterministicForDirect` + `SaveDirectAsync` + drain
   `channel.DomainEvents` through the publisher, mirroring
   `InboundConnectionWorkflow`'s dispatch). Invoke it **only** in the
   `PendingOffline` early-return branches and (as today) after step 5
   (`VerifyFetchedBundle`) succeeds — do **not** move persistence ahead of the
   bundle fetch: a non-transient step-4 failure or a bundle key-mismatch must
   not persist intent. The `existingChannel != null` guard keeps retries
   idempotent.
2. **`ConversationStateService` desired-build (~462-476):** map
   `isPendingOutbound: conv.IsPendingAcceptance` and snippet "Waiting for peer
   to accept connection request." when `LastMessageSnippet` is empty.
   `IsPendingAcceptance` is only ever set on our outbound channels — inbound
   channels are created `Active`.
3. **Delete the staged-row machinery entirely:**
   `StagePendingOutbound`, `OutboundPendingConnectionModel`, the
   preserve-staged block (~480-486), the staged-row branch of the
   `DirectChannelActivatedEvent` handler, and
   `AddConnectionDialogViewModel:295-302`. On `PendingOffline` the dialog
   awaits `LoadConversationsForPersonaAsync` directly — the persisted row
   arrives with a real `ConversationId`, so the dual-key/null-ID race and the
   whole volatile-row concept disappear (also removes the null-ID pin guard
   in UI-5).
4. **Relay-scoped matching:** `DirectChannel` is relay-scoped
   (`ChannelId.DeterministicForDirect`) but the pending-row matches at
   `ConversationStateService.cs:~482` and `:659` key on `PeerOrGroupId` alone —
   collides when the same peer is invited via two relays. The
   `DirectChannelActivatedEvent` handler must match
   `ConversationId == evt.ChannelId` (the event already carries `ChannelId`),
   and any residual peer-keyed dedup keys on `(PeerOrGroupId, RelayId)`.
5. **Cancel path:** `CancelOutboundRequest` has **zero production callers**
   (tests only) — either delete it and rely on the existing "Delete Contact"
   context item, or implement a channel-scoped cancel that removes only the
   single `PendingAcceptance` channel. Do **not** reuse
   `IPeerDeletionWorkflow` — it deletes every direct channel, message, ratchet
   session, routing row, and profile for the peer across **all** relays.
6. **Out of scope (flag):** no retry/resend worker exists — a pending row
   just waits. A "resend invite" action is a follow-up decision.

**Verify (`Percolator.Desktop.Tests` + `Percolator.Application.Tests`):**

- `OutboundConnectionWorkflow` tests: `PendingOffline` persists contact +
  `PendingAcceptance` channel **and** dispatches `DirectChannelCreatedEvent`;
  non-transient step-4 failure and step-5 bundle mismatch persist nothing;
  second `ConnectAsync` for the same peer reuses the channel.
- `ConversationStateServiceTests`: `IsPendingAcceptance` read model →
  `IsPendingOutbound` row with pending pill + snippet; activation matches by
  `ChannelId` (two relays, same peer → only the right row flips); no
  `ConversationId == null` rows can be produced.
- Manual: invite offline peer → row shows "Pending" → restart → row persists
  → peer accepts → single row flips to Connected, no duplicate.

---

## UI-4 — Disappearing timer: "none" stays in the protocol, is never a Desktop option

**Decision:** `null`/`0` remains valid domain + wire state —
`DisappearingMessageTimerRules.TryNormalize`, `ProtobufGroupWireCodec`,
`ChatService`, and `ChatPayloadHandler` are **untouched** (remote peers may
legitimately set "none"; zero Domain/Apps.Chat/Infrastructure/Integration
tests break). The restriction is Desktop presentation policy only:
`DEC-DESKTOP-DISAPPEARING-TIMER-DEFAULT` + `shell-flow.md` already mandate a
28-day default (`MaxTimerSeconds = 2_419_200`, 4 weeks) and no "Never" option.

**Change:**

1. `DisappearingTimerOption` (`InspectorModels.cs:16-25`): drop `Off` from
   `All` → the two inspector combos (`ProfileInspectorView.axaml:125-134`
   direct, `228-238` group) offer only `30s/5m/1h/1d/1w/4w`. Keep
   `ForSeconds(null)` returning `null` — unselected combo, matching how
   non-preset custom durations already behave.
2. **Explicit `2_419_200` write at channel creation** — persisted + sent on
   the wire, so `ExpiresAtUnixMs` is genuinely stamped and messages really
   expire (not a display lie):
   - *Direct — inbound:* `SetDisappearingTimerAsync` on
     `AcceptRequestAsync` post-approval (`PendingRequestsPanelViewModel`),
     where the channel is genuinely `Active` — sets it locally and sends
     `ExpirationTimerUpdateDto` to the initiator.
   - *Direct — outbound:* do **not** call `SetDisappearingTimerAsync` on the
     `ConnectAsync` `Connected` path — `ChatService.SetDisappearingTimerAsync`
     both persists **and** `SendPayloadAsync`s an `ExpirationTimerUpdateDto`,
     but the fresh channel is still `PendingAcceptance` (no peer routing
     capability/UAK persisted), so the send can fail or fire prematurely; and
     on `PendingOffline` that branch never runs anyway. Instead: either let
     the acceptor's `ExpirationTimerUpdateDto` set it upon acceptance, or
     write `2_419_200` locally on the `PendingAcceptance` channel **without**
     the wire send — only call `SetDisappearingTimerAsync` if/when an active
     channel still has `null`, treating a `SendPayloadAsync` failure as
     non-fatal since local persistence already succeeded.
   - *Group:* pass a timer through `CreateGenesis` (one epoch, no extra
     mutation), or post-create `SetGroupDisappearingTimerAsync` from
     `GroupCreationDialogViewModel`. Pick one at implementation time.
   - *Group invite accept:* leave — creator's timer is shared state.
3. **Honest `null` display:** a channel that is `null` in data (e.g., a
   remote peer set "none") keeps the combo unselected **and** keeps the
   header "⏱" pill hidden (`ApplyDisappearingTimer`'s `seconds is > 0`
   stays) — or shows a read-only "Off" — but never renders "4w" for data
   that isn't. Once the user picks any combo option the channel has a real
   timer; no Desktop path turns it off again.
4. `ProfileInspectorViewModel`: keep `_suppressOptionEvents` around the
   `SelectedTimerOption` load paths (`:199`, `:318`, `:438`).

**Verify:** `DisappearingTimerOption` tests (`All` has no 0s option;
`ForSeconds(null)` → `null`); new direct + group channels persist `2419200`
and show "4w"; a `null`-data channel shows unselected combo + hidden pill;
no "Off" in either combo; remote "none" → timer stays off end-to-end.

---

## UI-5 — Unified conversation list (All / Direct / Groups filter, recency + pin)

**Current:** `ChatsSidebarView.axaml` renders two collapsible sections —
DIRECT MESSAGES (lines 59-189) and GROUPS (191-265+) — each with its own `+`
button, `ItemsControl`, drag/drop (`SidebarDragDropBehavior`), and per-section
persisted ordering (`RelayChatOrderDto{DirectChannelIds, GroupChannelIds}` via
`SidebarLayoutKeys.Chats`, `ChatsSidebarViewModel.cs:444-614`).

**New layout:**

- Sidebar header keeps relay title; below it a compact **filter row** of three
  icon ToggleButtons (radio behavior): **All** (default), **Direct**,
  **Groups** — FluentAvalonia glyph candidates: `ChatMultiple`/`People`,
  `Person`/`Chat`, `PeopleTeam` (verify names). Persist filter selection per
  (persona, relay) — small `IDesktopSettingsRepository` key — or session-only;
  either is acceptable, note choice in code.
- Single `ItemsControl` bound to `VisibleConversations` — one
  `ConversationSummaryModel` `DataTemplate` for both kinds. Group rows get a
  small glyph badge on the avatar corner (e.g., `NerdIcon` people glyph) so
  type is scannable without sections. Add `IsDirect` / `IsGroup` bool
  properties to `ConversationSummaryModel` — compiled bindings
  (`AvaloniaUseCompiledBindingsByDefault=true`) need them for the badge and
  context-menu `IsVisible` bindings; don't bind to `Kind` enum comparisons.
- **Ordering is canonical in `ConversationStateService`, not the view model:**
  sort `desired` by `(IsPinned desc, LastActivityUtc desc)` **before**
  `SyncInPlace`. `ObservableListDiff` only emits a collection change on
  add/remove/**move** — an in-place `IsPinned` or `LastActivityUtc` mutation
  on an existing row never fires `ObserveChanged()`, so a sidebar-side sort
  would silently drift. Pin toggles must route through the service so it can
  re-sort and emit the move.
- **Pin state via a dedicated service — do not split ownership:** introduce
  `IConversationPinStateService` mirroring `IConversationMuteStateService`
  (per-persona pinned channel IDs, single per-persona setting), consumed by
  `ConversationStateService` enrichment — the `[UISS-011]` single-owner
  pattern. Do **not** stash pins in per-relay `RelayChatOrderDto` owned by
  `ChatsSidebarViewModel` — that splits reads/writes across two owners.
  Drop `RelayChatOrderDto` entirely (both ordering lists and any pin field).
- **Pin re-sort:** mirroring `ConversationMuteStateService`'s in-place
  `match.IsMuted = ...` handler is not enough — an in-place flip emits no
  collection event, so the row won't move. `ConversationStateService`'s
  `ConversationPinChanged` handler must update `match.IsPinned` **and**
  re-sort `_conversationsList` on the UI thread (re-run `SyncInPlace` against
  a re-sorted desired list) so `ObservableListDiff` emits the `Move`.
- **Remove:** `IsDirectSectionExpanded`/`IsGroupsSectionExpanded`, section
  toggle headers, `SidebarDragDropBehavior` on conversation rows,
  `ReorderDirectConversationAsync`/`ReorderGroupConversationAsync`,
  `ApplyPersistedOrder`, `DropConversationAsync`.
- **`+` affordances:** keep both icon buttons on the filter row (Add
  connection / Create group) — small, always visible, no mode-dependence.
- Context menus: single flyout with `IsVisible` per `IsDirect`/`IsGroup`
  (existing items: Contact/Group Info, Mute/Unmute, Clear History, Delete
  Contact vs Leave Group, plus Pin/Unpin; pending rows keep the restricted
  set).
- **Empty states per filter** (no rows): All → "No conversations yet — add a
  connection or create a group."; Direct → "No direct messages."; Groups →
  "No groups yet — create or join one."
- Keep `SyncInPlace` key `(Kind, ConversationId, PeerOrGroupId, RelayId)`.
  Pending rows now have real `ConversationId`s (UI-3) — pinnable like any
  other row, no null-ID guard needed.
  Selection: if the active conversation is filtered out of view, keep the
  conversation open but no row highlighted (note decision; alternative is
  auto-switching filter to All).

**Verify (`ChatsSidebarViewModel` + `ConversationStateService` tests):**
filter projections; canonical order (pinned-first, recency within buckets);
pin/unpin via service emits a move (sidebar re-sorts without reload); pin
persistence roundtrip per persona; unread counts survive; empty-state text
per filter.

---

## UI-6 — Group avatar not updating in the chat list (bug — verify then fix)

**Pipeline (verified reading `main`):**

`ChatChannels.GroupAvatarSerializedReference` (written by
`SqliteChannelRepository.MapGroupProfileToEntity` on every `SaveGroupAsync`)
→ `SqlConversationListQueryService` computes `AvatarHash` =
`SHA256(ref)[..16]` (`SqlConversationListQueryService.cs:353-356`)
→ `ConversationStateService.FetchConversationsAsync` seeds
`avatarByPeer[new PublicIdentityId(channelId)]` via
`GroupAvatarCache.GetAvatarAsync(channelId, AvatarHash)` (lines 567-574)
→ desired model `AvatarBytes` → `SyncInPlace` update callback mutates the
shared `ConversationSummaryModel` (line 496) → `PeerAvatar` re-renders
(`PngBytesToBitmapConverter` caches per byte-array reference — a new array
always decodes fresh).

**Ruled out (verified):** `SqliteChannelRepository.UpsertGroupAsync` *does*
call `MapGroupProfileToEntity` on both insert and update — the persisted
reference column is written on every save path. `GroupLifecycleService.
SetGroupAvatarAsync` *does* publish `GroupStateChangedApplicationEvent`.

**Confirmed bug — `ChatView` header avatar never updates live:**
`ChatViewModel` only calls `UpdateConversationMetadata()` (which sets
`ConversationAvatarBytes = match.AvatarBytes` at ~870) when
`_conversationStateService.Conversations.ObserveChanged()` fires. An avatar
edit mutates `existing.AvatarBytes` in place via `SyncInPlace` — no
add/remove/move, no collection event — so the header avatar stays stale until
the conversation is reopened. Fix: in `ChatViewModel`, subscribe to the
matched `ConversationSummaryModel.PropertyChanged` (or to
`GroupStateChangedApplicationEvent`) and refresh `ConversationAvatarBytes`/
title on change.

**Remaining suspects for the list itself** (sidebar rows share the same
`ConversationSummaryModel` instances, so an in-place `AvatarBytes` set
*should* propagate — the failure is upstream of the model):

- **Suspect A — hint staleness** (`GroupAvatarCache.GetAvatarCoreAsync:44-48`):
  `hinted.Hint == hint` returns bytes blindly. If `AvatarHash` doesn't change
  across an avatar update, the sidebar serves stale bytes forever while the
  inspector (`hint: null`, always re-queries the profile) stays fresh.
- **Suspect B — reload filtered out:** remote/roster changes rely on
  `GroupRosterSynchronizedApplicationEvent` plus the `relevant` filter
  (`ConversationStateService.cs:258-273`) — a change emitted for a channel
  outside the current persona/relay scope is correctly dropped, but verify
  the exercised path actually emits *some* event this subscription accepts.
- **Suspect C — reload raced/coalesced:** the `_reloadRequests` throttle can
  collapse a burst so the last load ran before the avatar write committed.

**Investigation steps (in order):**

1. Reproduce; after `SetGroupAvatarAsync`, confirm `AvatarHash` in the next
   read model differs from the cached `hinted.Hint`.
2. Temp-log `GetAvatarCoreAsync` — hint-hit / ref-match / download path taken.
3. Temp-log `ConversationStateService` reload triggers and whether the
   post-reload model's `AvatarBytes` actually differs.

**Likely fixes (pick after root cause):** drop the hint fast path or
revalidate `RefHash` on hinted hits (the profile query is a local SQLite read
— cheap); fix the event/reload gap; plus the confirmed `ChatViewModel`
subscription fix regardless.

**Verify:** `GroupAvatarCacheTests` — hinted call never returns stale bytes;
`ConversationStateServiceTests` — avatar mutation → `AvatarBytes` flips;
`ChatViewModel` tests — in-place `AvatarBytes` change refreshes
`ConversationAvatarBytes`; manual: set/change/remove a group avatar → list,
header, inspector all update live.

---

## UI-7 — Collapse chats sidebar by re-clicking the relay; remove hamburger

**Current:** `GlobalNavigationButton` hamburgers in `ChatView.axaml:52-57` and
`MainWindow.axaml:63-73` (the empty-state header exists *only* for the
hamburger). Both call `MainWindowViewModel.ToggleChatsSidebarCommand` →
`IsChatsSidebarOpen` two-way-bound to `ChatsSidebarSplitView.IsPaneOpen`;
code-behind handles the 850px overlay/inline breakpoint and
`_sidebarOpenBeforeCollapse` (`MainWindow.axaml.cs:274-313`).

**Verified:** `TransportsSidebarView.axaml` relay tiles are `Button`s bound
to `SelectRelayCommand` (not `ListBox.SelectedItem`), so re-clicking the
selected relay *does* fire `SelectRelay` — the hook point works.

**Change:**

1. **`IShellNavigationStateService`** — add
   `ReadOnlyReactiveProperty<bool> IsChatsSidebarOpen`,
   `SetChatsSidebarOpen(bool)`, `ToggleChatsSidebar()` — mirroring the
   `IsInspectorOpen` ownership pattern (nav service authoritative).
2. **`MainWindowViewModel`:** mirror the property exactly like
   `IsInspectorOpen` — subscribe service→VM; write back in
   `OnIsChatsSidebarOpenChanged` when the SplitView mutates it (pane drag,
   light-dismiss at the 850px breakpoint). Audit `MainWindow.axaml.cs`
   (`_sidebarOpenBeforeCollapse`, `OnChatsSidebarPropertyChanged`) so the
   breakpoint logic stays consistent with the service-backed binding.
3. **`TransportsSidebarViewModel.SelectRelay`** (`:181-187`): the same-relay
   branch must call `_navigationService.ToggleChatsSidebar()` and **return
   before touching `SelectedRelay`** — setting `SelectedRelay = match` fires
   `OnSelectedRelayChanged` → `NavigateLeftRail`, and the method's trailing
   `NavigateLeftRail` call would double-navigate:
   ```csharp
   if (ActiveTarget.CurrentValue is LeftRailTarget.RelayTarget rt
       && rt.RelayIdentityId == relayIdentityId)
   {
       _navigationService.ToggleChatsSidebar();
       return;
   }
   /* existing SelectedRelay/navigate path */
   _navigationService.SetChatsSidebarOpen(true); // select + expand
   ```
4. **Remove the hamburgers:** delete the `ChatView.axaml` button (and its
   column — `Auto,*,Auto` → `*,Auto`) and the whole `MainWindow.axaml:63-73`
   empty-state header `Border` (its sole purpose was the button; adjust the
   inner `Grid RowDefinitions="Auto,*,Auto"` → `"*,Auto"` and row indices).
   Keep `ToggleChatsSidebarCommand` — `Ctrl+B` binds to it (item 5); it now
   delegates to the nav service. Update the
   header comments (`ChatView.axaml:13-16,45`).
5. **Discoverability below 850px:** removing the hamburgers removes the only
   visible expand control when the pane auto-collapses at the breakpoint.
   Mitigate with a `Ctrl+B` keybinding (mirroring the `Ctrl+I` pattern in
   `MainWindow.axaml`) bound to `ToggleChatsSidebarCommand`, and/or a subtle
   affordance on the active relay tile (`RelayChannelModel.ToolTipText`:
   "click again to collapse chats").

**Verify:** click selected relay → pane toggles; click different relay while
collapsed → selects + expands; no double `NavigateLeftRail` on re-click;
`Ctrl+B` works at all widths; 850px overlay/inline transition and
`_sidebarOpenBeforeCollapse` restore still work; `Ctrl+I` unaffected.

---

## UI-8 — Brand icons: `percolator.full` for Desktop, `percolator.simple` for Simulator

**Sources:** `Assets/Icons/percolator.full.ico` (+ `.png`) at repo root for
the desktop app; `percolator.simple.ico` (+ `.png`) for the simulator.
`generate_icon.py` is the regeneration script — treat `Assets/Icons/` as
canonical.

**Current state:** neither app sets an icon anywhere. No
`<ApplicationIcon>` in either csproj (exes carry the default PE icon), no
`Icon=` on any `Window`, and `Percolator.Simulator/Assets/avalonia-logo.ico`
is an unreferenced template leftover. The only icon-like asset in use is
`Percolator.Desktop/Assets/tray-icon.png` (`App.axaml:12`).

**Window inventory — 19 total:** Desktop has **12** `Window` subclasses
(`MainWindow`, `PersonaProfileDrawerWindow`, the six Startup windows
[`StartupWindow`, `CreatePersonaDialogWindow`, `DeletePersonaDialogWindow`,
`ExchangeCreationWindow`, `ExchangeManageWindow`,
`StopUsingExchangeDialogWindow`], `GroupCreationDialog`,
`QuickSwitcherDialog`, `AddConnectionDialog`, `ShareInvitationDialog`).
Simulator has **7** (`MainWindow` plus `AddExchangeDialog`,
`AddPersonaDialog`, `ConnectToPeerDialog`, `LinkExchangeDialog`,
`NewGroupDialog`, `ShareInvitationDialog`). Too many for per-window
attributes — set `Icon` once per app.

**Change:**

1. **Desktop** — link (don't copy) so the canonical files stay single-source:
   - `Percolator.Desktop.csproj`:
     `<ApplicationIcon>..\..\Assets\Icons\percolator.full.ico</ApplicationIcon>`
     (PE/exe icon) plus
     `<AvaloniaResource Include="..\..\Assets\Icons\percolator.full.ico" Link="Assets\percolator.ico" />`
     so it's addressable as `avares://Percolator.Desktop/Assets/percolator.ico`.
   - `Percolator.Desktop/App.axaml`: one
     `<Style Selector=":is(Window)"><Setter Property="Icon" Value="/Assets/percolator.ico" /></Style>`
     covers all 12 windows (title bar + taskbar). The selector **must** be
     `:is(Window)` — a bare `Window` selector matches only the exact type and
     never subclasses like `MainWindow`/`StartupWindow`/dialogs. Verify the
     setter value converts `string → WindowIcon` at build time; if not, use
     `<Setter.Value><WindowIcon Source="/Assets/percolator.ico" /></Setter.Value>`.
   - Tray: point `App.axaml:12` at the new asset (`.ico` works for `TrayIcon`
     too — or link `percolator.full.png` and use it). Remove/retire the old
     `tray-icon.png` once swapped.
   - `ApplicationIcon` is a no-op off Windows; harmless.
2. **Simulator** — same pattern with `percolator.simple.ico`:
   `<ApplicationIcon>` in `Percolator.Simulator.csproj`, linked
   `AvaloniaResource` as `Assets\percolator.ico`, the same
   `Style Selector=":is(Window)"` in `Percolator.Simulator/App.axaml` covering all
   7 windows, and **delete `Assets/avalonia-logo.ico`**.

**Verify:** build both projects on Windows; check taskbar + title bar +
explorer exe icon + tray for Desktop (including a Startup window and a
dialog — styles must reach them), taskbar/title bar for Simulator; confirm
`avalonia-logo.ico` is gone and no stale `avares` path remains.

---

## Cross-cutting

- **Docs:** update `shell-flow.md` — §2 (sections → unified list + filter +
  pin), §3 header ("Clicking the header title or avatar … opens the
  inspector" → remove; add relay-click collapse; drop the Relay pill mention).
  `Design.md` `DEC-DESKTOP-DISAPPEARING-TIMER-DEFAULT` already matches UI-4.
- **Specs:** read `spec/View.spec.md`, `ViewModel.spec.md`,
  `UiStateService.spec.md`, `CodeBehind.spec.md` before editing governed files
  (each file header requires it). [UISS-002]/[UISS-011] apply to the
  pending-row and pin enrichment work.
- **Suggested order:** UI-1, UI-2, UI-7, UI-8 (small, isolated) → UI-4
  (medium — creation-time writes touch Application flows) → UI-3 (medium,
  Application + Desktop) → UI-5 (largest UI reshape) → UI-6
  (investigate-first bug).
- **Tests:** extend `Percolator.Desktop.Tests` — `ConversationStateServiceTests`
  (pending dedup/activation, pin enrichment, avatar), `ChatsSidebarViewModel`
  tests (filter/pin), `GroupAvatarCacheTests`, timer-option tests;
  `Percolator.Application.Tests` — `OutboundConnectionWorkflow` pending
  persistence.
