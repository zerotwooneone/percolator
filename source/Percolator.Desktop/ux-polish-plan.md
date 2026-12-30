# Desktop Chat UX Polish

Working plan for the `polish/desktop-ux` worktree. Items are grouped into
vertical feature slices. Each item lists the confirmed root cause (with code
references), the fix, and options where a design choice is needed.

---

## Refinement Status Gate

- [x] Lens 1: Scope & Feature Slice Framing
- [x] Lens 2: Onion Architecture & Primitive Obsession
- [x] Lens 3: Threat Modeling & Security Posture
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design
- [x] Lens 5: Cross-Layer Infrastructure Alignment

**Implementation Gate: UNLOCKED**

### Lens evaluations

- **Lens 1 — Scope & Feature Slice Framing:**
  - **Claim verification:** `TickExpirations()` (`ChatViewModel`),
    `Foreground="White"` hardcodes (`ChatView.axaml` ~317-341),
    `Button.danger` (`CustomStyles.axaml`), duplicate header
    (`MainWindow.axaml` ~75-85 + `ChatView.axaml`),
    `MaybeTrackSelectedConversation`, `IBlobStorageService`,
    `MediaAttachmentDto`, `IDesktopSettingsRepository`,
    `RelayMutationDelta`, `LocalBlobKey`, `zkGroupCrypto`,
    `GroupCreationDialog`, `PeerAvatar`, and
    `GroupRosterProfileSyncService` all confirmed in tree.
  - **Negative scope locked** (see `## Out of Scope` below) to prevent
    speculative bloat by parallel AI workers — notably banning Desktop
    HTTP scraping for link previews, per-member group read rosters,
    remote relay avatars, and non-requested messaging features.
  - **Vertical slices & Wave 1 file-disjointness fix:** caught a Wave 1
    overlap where both `wt-domain-timestamps` and `wt-apps-chat-events`
    edited `ChatService.cs`. Refactored Wave 1 into 3 vertical,
    file-disjoint feature slices:
    1. `wt-messaging-core` (`Features/Messaging/` + Slice C + A2/A3/A4 events)
    2. `wt-group-profiles` (`Features/Groups/` + Signal GV2 avatar/description + Simulator)
    3. `wt-media-attachments` (`Features/Media/` — relayed encrypted blob upload workflow)
  - **Orchestration decomposition:** `ChatViewModel.cs` is already ~1,159
    lines; new multi-step flows (relayed blob attachment upload,
    emoji/Nerd-Font catalog + recents, transcript scroll/pagination) are
    explicitly decomposed into focused collaborators inside
    `Features/Chats/` rather than accreting into `ChatViewModel`.
  - **Minimal API surface:** new UI helpers (`EmojiCatalogService`,
    `ChatTranscriptTemplateSelector`, bubble/composer internals) stay
    `internal` (tested via `InternalsVisibleTo`).
  - **A4 worktree boundary:** A4 items touching `ChatView.axaml` (🤝
    dedup, safety banner) stay in `wt-chat-integration` (Wave 3);
    `wt-chat-bubble` owns only control/theme-level fixes.
- **Lens 2 — Onion Architecture & Primitive Obsession:**
  - **Ban flag arguments (refactored A2):** `MarkAsReadCommand` uses an
    explicit `ReadReceiptPolicy` domain enum (`Send | LocalOnly`) — zero
    `bool` flag arguments.
  - **Eliminate primitive obsession (new Value Objects & Enums, zero
    implicit/explicit cast operators):**
    - `GroupDescription` VO (`Create(string)` with max-length & trim rules)
      and `GroupAvatarState` discriminated union (`None | Custom(...)`) on
      `GroupChannel` — zero raw `byte[]` or infrastructure types in
      `Percolator.Domain`.
    - `TimelineSortKey` / domain ordering method on `ChatMessage`
      (`OrderingTimestampUnixMs` + `PayloadId` tie-breaker) so callers
      never perform raw `ulong` clock arithmetic.
    - Explicit policy enums for user settings instead of naked booleans:
      `ReadReceiptPreference` (`Enabled | Disabled`),
      `ComposerEnterBehavior` (`SendOnEnter | NewlineOnEnter`),
      `P2pDisclosurePromptPolicy` (`AlwaysPrompt | Suppressed`).
    - `MessageClusterPosition` enum (`Single | First | Middle | Last`) for
      bubble grouping geometry.
  - **Discriminated unions over nullable doublets:**
    - `ComposerMode` (`Compose | Reply(ChatMessageSnapshot) |
      Edit(ChatMessageSnapshot)`) and `ComposerGate` (`Ready |
      PendingAcceptance | SafetyNumberChanged`) in `ChatComposer` /
      `ChatViewModel`.
    - `TranscriptRow` closed record hierarchy (`MessageRow |
      DateSeparatorRow | UnreadDividerRow | LoadMoreRow`) in
      `ChatTranscriptView`.
  - **Aggregate completeness & atomic persistence:**
    - `GroupChannel.UpdateProfile(actorId, description, avatarState,
      timeProvider)` enforces `ChannelRole.Admin`, increments
      `CurrentEpoch`, and persists atomically via
      `_channelRepo.SaveGroupAsync` inside `CommitGroupMutationAsync` (no
      partial `UpdateGroupAvatarAsync` side-door repository methods).
    - `GroupChannel.ChangeMemberRole` enforces flat Signal admin parity
      and last-admin invariant (`adminCount > 1` on self-demotion) inside
      the aggregate root, not only in Desktop UI.
  - **Shared Kernel & boundary purity:** all UI/presentation types
    (`TranscriptRow`, `ComposerMode`, `EmojiEntry`, `MessageClusterPosition`)
    stay strictly inside `Percolator.Desktop`; `Percolator.Domain` gains
    only pure domain VOs with zero serialization/storage/UI dependencies.
- **Lens 3 — Threat Modeling & Security Posture:**
  - **`SYS-KEY-CHANGE-TRUST-HALT` enforced in UI (A4/F3):**
    `ComposerGate.SafetyNumberChanged` actively gates/disables sending in
    `ChatComposer` with an inline amber banner + `[Review]` action to
    acknowledge the rotated key in `Contact Info` (closing the current
    advisory-only gap).
  - **`SYS-UNTRUSTED-ENDPOINT-CONSENT` & `SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`:**
    - Relayed attachments (`MediaAttachmentDto`) and encrypted group
      avatars auto-fetch **only** from the active conversation's linked
      relay; any unlinked relay URI requires explicit consent and rejects
      unapproved schemes/loopback/link-local addresses.
    - No Desktop HTTP fetching for link previews (enforced in Negative Scope).
    - Direct P2P `P2pDisclosurePromptPolicy.Suppressed` ("Do not notify me
      again") defaults to `AlwaysPrompt`, is resettable in Settings, and
      the `+` menu item **always** retains the explicit `"reveals IP"`
      label (`SOUP-DATACHANNEL-ANO-SDP-IP-CANDIDATE-EXPOSURE`).
  - **Cryptographic parity & anti-impersonation:**
    - Group avatars and descriptions are E2EE with the group master key
      (`LocalBlobKey` / `zkGroupCrypto`) — zero plaintext metadata on relay.
    - Slice C defeats peer clock-skew timeline injection using relay-stamped
      `EnqueuedAtUtc` (`context.ReceivedAtUtc`) as authoritative incoming
      sort key.
    - `HandleReadReceiptAsync` verifies sender membership and marks only
      the local owner's own outgoing messages (`msg.AuthorId == localOwnerId`).
    - `ReadReceiptPreference.Disabled` emits zero `ReadReceiptDto` wire
      traffic (no reading-time/presence leak) while still clearing local
      unread badges.
  - **Resource starvation & vault-lock zeroization:**
    - Enforce max byte-size & image-dimension bounds on group avatars and
      relayed attachments before decode (decompression-bomb defense).
    - Bounded pagination (`100`/page), capped emoji recents (`24`),
      local-only bundled emoji/Nerd-Font catalog (zero network fetches).
    - Decoupling file transfers from `SessionScopeFactory` LRU eviction
      must **preserve** cancellation/teardown on Vault Lock and Persona
      Switch (`INV-DESKTOP-STEALTH-ACTIVATION-GATE`).
- **Lens 4 — High-Value, Low-Brittle Unit Test Design:**
  - **Anti-pattern bans enforced across all waves:** no testing private
    helpers, no exact mock call-count assertions unless verifying genuine
    idempotency, no brittle string-matching on error messages or
    serialized payloads — assert observable state transitions,
    authorization boundaries, and `DomainResult` outcomes only.
  - **`Percolator.Domain.Tests` (Inner Ring):**
    - `GroupChannel.UpdateProfile`: admin updates `GroupDescription` /
      `GroupAvatarState` and increments `CurrentEpoch`; non-admin rejected;
      over-length/invalid description rejected; atomic rehydration preserves
      profile state.
    - `GroupChannel.ChangeMemberRole`: admin promotes member; admin demotes
      or removes another admin (Signal flat-admin parity); self-demotion
      succeeds when `adminCount > 1` and fails when `adminCount == 1`.
  - **`Percolator.Apps.Chat.Tests` (Messaging, Slice C, Media):**
    - **Slice C clock skew & tie-break:** skewed past/future peer
      `TimestampUnixMs` orders by `ReceivedAtUnixMs` while preserving
      `TimestampUnixMs` for display; same-ms bursts tie-break
      deterministically by `PayloadId`.
    - **A2 read receipts & group safety:** `ReadReceiptPolicy.LocalOnly`
      marks local rows read, emits `ChannelMessagesReadEvent`, and sends
      zero wire receipts; `ReadReceiptPolicy.Send` marks local + emits
      event + sends receipt; skewed peer timestamps don't strand earlier
      unread messages; group `HandleReadReceiptAsync` marks only
      `localOwnerId`'s outgoing messages.
    - **A4 outbound events & A1 reactions:** outbound send/edit/delete
      publish `ChannelPayloadAppendedEvent`; reaction add/remove
      idempotency and group removal at count 0.
    - **Fault tolerance:** single attachment upload failure returns
      `DomainResult.Failure` without corrupting draft or aborting
      subsequent sends; oversized/invalid avatar or attachment rejected
      prior to decode.
  - **`Percolator.Infrastructure.Tests` (Persistence & Queries — SQLite
    suites live here; there is no `Infrastructure.Sqlite.Tests` project):**
    - `SqlChatMessageQueryService`: backward pagination across skewed
      clocks and same-ms bursts returns disjoint, deterministic pages;
      expired messages (`ExpiresAtUnixMs <= now`) filtered out.
    - `SqlConversationListQueryService`: `latestByChannel` and
      `UnreadCount` use `ReceivedAtUnixMs` ordering and clear to `0` after
      `MarkAsReadAsync`.
  - **`Percolator.Desktop.Tests` (VMs, Services, & Avalonia Headless UI):**
    - **VMs/Services:** `ChatViewModelTests` (A1 toggle + toast, A2 mutual
      reciprocity capping outgoing status at `Delivered` when disabled, A3
      persisted timer load + Signal-style expiration removing expired items,
      A4 `ComposerGate.SafetyNumberChanged` disabling send, Slice C
      sorted-insert, D optimistic `Sending`/`Failed` + retry),
      `ChatReloadCoordinatorTests` (single emit + off-UI-thread),
      `SessionScopeFactoryTests` (6th-chat LRU eviction preserves active
      transfers; Vault Lock / Persona Switch cancels them),
      `ConversationStateServiceTests` (`ChannelMessagesReadEvent` clears
      unread + updates relay counts), `ProfileInspectorViewModelTests`
      (timer load + apply-on-select, close on chat switch, last-admin
      self-demotion guard), `EmojiPickerViewModelTests` (CLDR + Nerd Font
      search, recents cap 24, `Emoji.Create` accepts curated Nerd glyphs).
    - **Avalonia Headless (`AvaloniaHeadlessSetup`):**
      `ChatMessageBubbleTests` (pseudo-classes, hover bar hidden on
      `:tombstone`, `ReactionChip` `:reacted`), `ChatComposerTests`
      (tunneling Enter vs Shift+Enter, empty Enter blocked, focus on
      `DataContextChanged`), `ChatTranscriptViewTests` (sticky-bottom pin,
      scrolled-up offset preservation + `"N new messages"` pill,
      `TailVisibleChanged` focus gating).
    - **Architecture guardrails:** `SourceIntegrityTests`,
      `DesktopArchitectureBoundaryTests`, `DesktopContainerAndViewSmokeTests`.
- **Lens 5 — Cross-Layer Infrastructure Alignment:**
  - **Protobuf schemas (`Percolator.Infrastructure/Protos/`):**
    - `anonymous_group.proto`: add `GROUP_MUTATION_ACTION_MODIFY_DESCRIPTION = 9`
      and `GROUP_MUTATION_ACTION_MODIFY_AVATAR = 10` (reusing
      `CommitRosterMutationRequest.encrypted_field = 7`), plus
      `optional bytes encrypted_description = 8` and
      `optional bytes encrypted_avatar = 9` on `CreateGroupRequest` and
      `FetchGroupStateResponse`. Relay `AnonymousGroupRelayService` stores
      and returns both fields as opaque ciphertext.
    - `group_wire.proto`: map new `GroupLedgerMutationKind` values
      (`ModifyDescription`, `ModifyAvatar`) onto existing `mutation_kind`.
    - `authenticated_relay.proto`: zero changes needed (`enqueued_at_utc`
      field 3 already flows per envelope for Slice C).
  - **SQLite tables — direct schema update, no migrations/backfills (`Percolator.Infrastructure.Sqlite`):**
    - **Pre-release greenfield policy:** there are **no existing users**,
      so update the SQLite schema directly in place (no EF Core migration
      files, no data-backfill SQL, no wire/DB backwards-compatibility
      shims; drop/recreate local dev DBs as needed).
    - `ChatMessageEntity` (`ChatMessages`): add `ulong ReceivedAtUnixMs`
      + composite index `(ChannelId, ReceivedAtUnixMs DESC, Id DESC)`.
    - `ChatChannelEntity` (`ChatChannels`): add `string? Description` and
      `byte[]? AvatarReferenceBlob` (mirroring `PeerProfileEntity`).
  - **Port-to-adapter alignment:**
    - `ChatService` injects existing `IEventPublisher` (Stage 2 DI).
    - `SqlChatMessageQueryService` & `SqlConversationListQueryService`
      implement `ReceivedAtUnixMs` ordering, cursor tie-breaking, and
      persisted timer/group-profile projection.
    - `IRelayedAttachmentUploadService` adapts existing Scoped
      `IBlobStorageService` (`DesktopSessionServiceCollectionExtensions`).
    - `IDesktopSettingsRepository` persists `ReadReceiptPreference`,
      `ComposerEnterBehavior`, `P2pDisclosurePromptPolicy`, and capped
      `EmojiRecents`.
    - `Percolator.Simulator` (`PersonaNodeFacade`) gains group-profile
      update parity.
  - **Retention & pruning:** `RelayBlobRetentionPruner` covers relay-side
    blob TTLs; verify/add local expired-message + cached-blob cleanup so
    Signal-style vanished messages do not accumulate in SQLite.
  - **Excise obsolete artifacts:** remove `ReactionPickerFlyout.*`,
    composer `CycleDisappearingTimerCommand` + draft `ExpireAfterSeconds`,
    duplicate `ChatView`/`MainWindow` header chrome, and `ChatsSidebarView`
    `GridSplitter` split rows.

---

## Out of Scope (Negative Scope — Lens 1)

Explicitly excluded from this PR so parallel workers do not add
speculative complexity:
- **No Desktop HTTP fetching for link previews:** `ChatMessageBubble`
  renders existing `LinkPreviewDto` cards only; auto-fetching arbitrary
  URLs from the client is out of scope (IP-disclosure hazard).
- **No per-member group read-receipt rosters** ("Read by Alice, Bob"):
  scalar `ReadAtUnixMs` ("read by at least one member") only.
- **No remote relay profile images / left-rail relay redesign:** keep
  left-rail relay icons untouched in this PR (local identicons deferred).
- **No group invite links, public discovery, or member-edit permission
  toggles:** group profile edits remain admin-only.
- **No voice messages, calling, stickers, message forwarding, pinning,
  or full-history search.**
- **No custom OS window chrome / Mica title-bar rewrite.**
- **No Settings screen redesign:** add only the 3 toggles
  (`SendReadReceipts`, `SendOnEnter`, `SkipP2pIpDisclosureWarning`) to
  the existing Settings surface.

---

## Slice A — Correctness fixes (bugs; no design decisions needed)

### A1. Emoji reaction removal doesn't work

**Symptom:** clicking an emoji chip under a message, or re-picking the same
emoji in the picker, does nothing on my own reactions.

**Root cause (confirmed):** the removal path exists end-to-end —
`ChatService.RemoveReactionAsync` → `ChatMessage.RemoveReaction` (per-
`(ReactorId, Emoji)` rows) → `RemoveReactionCommand` →
`ReactionUpdateDto(ReactionAction.Remove)` — but `Percolator.Desktop` has
**zero references** to any of it. `ChatViewModel.HandleAddReactionAsync`
is the only dispatch, and `ChatMessage.AddReaction` is idempotent per
(reactor, emoji), so re-clicking your own reaction just re-adds it.

**Additional verified defects in the same flow:**
- `ReactionPickerFlyout.axaml.cs` has **no dismiss logic** — only
  `InitializeComponent()`; picking an emoji leaves the flyout open.
- `HandleAddReactionAsync` and `HandleDeleteMessageAsync` swallow the
  `DomainResult` — failures are silent, unlike `SendMessageAsync` which
  toasts on failure.
- Tombstoned (deleted/expired) messages still render the Add Reaction and
  Delete affordances in `ChatView.axaml`.

**Fix:**
- Toggle semantics: when the current user has reacted to that emoji group
  (`Reactors.Contains(myId)` in `ChatViewModel` ~348), dispatch
  `RemoveReactionCommand`; otherwise `AddReactionCommand`. Apply to both
  entry points (emoji chip, picker flyout). The hover-bar quick-react and
  chip toggle land with F1/F4.
- Dismiss the flyout after selection (moot once F4 replaces
  `ReactionPickerFlyout` — the new control auto-dismisses).
- Surface failures via the same toast path `SendMessageAsync` uses.
- Hide reaction/delete affordances when `IsTombstone`.
- Server semantics already verified: removal deletes only the caller's row;
  count decrements; chip disappears at zero.
- Minor: `SqlChatMessageQueryService` hardcodes `HasReactedByCurrentUser:
  false` (~219); VM compensates — leave or thread through properly.

### A2. DM unread badge never clears

**Root cause (confirmed):** `UnreadCount` is computed correctly
(`SqlConversationListQueryService` ~103: inbound, `ReadAtUnixMs == null`),
and `ChatService.MarkAsReadAsync` exists — but **nothing in
`Percolator.Desktop` calls it**.

**Wiring gap (verified):** `ChatService` has **no `IEventPublisher`
dependency** — `MarkAsReadAsync` updates SQLite and sends the read receipt
but publishes nothing. `ConversationStateService` reloads only on
`ChannelPayloadAppendedEvent` and lifecycle events, so the badge will not
refresh after marking read. Fix needs a `ChannelMessagesReadEvent` (or
equivalent) published on mark, or an explicit reload hook.

**Decided policy (Signal model — global opt-in/opt-out with mutual reciprocity):**
- Single global privacy setting (`SendReadReceipts`, persisted in
  `IDesktopSettingsRepository`, exposed in Settings) applying to **both
  DMs and Groups**:
  - **Local unread clearing always runs** (sets `ReadAtUnixMs` on incoming
    messages so badges clear on view regardless of the privacy setting).
  - **Outbound `ReadReceiptDto` is gated** on `SendReadReceipts == true`.
    Model the variant as a `ReadReceiptPolicy` domain enum
    (`Send`/`LocalOnly`) on `MarkAsReadCommand` — **not** a `bool` flag
    argument (Lens 2). Alternative shape if preferred: split into
    `MarkAsReadAsync` (local-only) + a separate `SendReadReceiptAsync`.
  - **Mutual reciprocity in UI:** when `SendReadReceipts == false`, cap
    outgoing message display status at `Delivered` (hide peer `Read` ticks).
- **Group read-receipt safety:** `ChatMessage` currently stores a scalar
  `ReadAtUnixMs` (not per-member). Fix `HandleReadReceiptAsync` so group
  receipts only mark the local owner's own outgoing messages read ("read
  by at least one member") rather than misattributing read state to other
  members' messages.
- `MarkAsReadAsync` bulk-marks via `msg.TimestampUnixMs <= target` —
  cross-clock comparison that depends on Slice C; a peer whose clock jumps
  backward leaves older unread messages marked unread.
- Reuse the `MainWindow?.IsActive == true` focus check from
  `DesktopNotificationCoordinator` rather than duplicating it.

**Fix:**
- Invoke `MarkAsReadAsync` on conversation open, on arriving-at-bottom for
  new incoming while the view is active and focused, and on window
  re-focus.
- Publish a read-state event (or explicit reload) so
  `ConversationStateService` → `PushRelayUnreadCounts` refreshes.
- Edge cases: scrolled-up history browsing must not bulk-mark; never mark
  while unfocused/minimized.

### A3. Expiring-timer composer button is fake (and a removal trap)

**Current:** `ChatComposer.axaml` ~50 — `CycleDisappearingTimerCommand`
cycles `ExpiringTimerLabel` values next to the input. Undiscoverable and
duplicates the inspector's dropdown.

**Hidden bugs (verified):**
- `ChatViewModel.ExpireAfterSeconds` only mutates the volatile
  `ChatDraftModel` — `SendMessageCommand` has **no timer argument**
  (`ChatViewModel.cs` ~691). Actual disappearing timers come from
  `channel.DisappearingMessageTimerSeconds` in `ChatService`.
- `ProfileInspectorViewModel` resets `SelectedTimerOption = null` on load
  (lines 259, 358) — the inspector **never shows the channel's current
  timer**; it always opens blank.

**Consequence:** deleting the composer button as originally planned leaves
the header indicator (`IsExpiringMessagesEnabled`/`ExpiringTimerLabel`)
permanently dead, since nothing else sets `ExpireAfterSeconds`.

**User report:** "expiring messages just doesn't seem to work at all."
The end-to-end path does exist — `ChatService` stamps `ExpiresAtUnixMs`
from `channel.DisappearingMessageTimerSeconds` on send (~103/125), the
inspector's `SetDisappearingTimerAsync` persists the channel timer via
`directChannel.SetDisappearingMessageTimer` (~195), and the query layer
filters `ExpiresAtUnixMs <= now` (~43). Most likely the composer button
(fake) is what the user exercised; still verify outbound `ExpiresAt`
stamping and expiry filtering end-to-end during implementation.

**Fix:**
- First wire the **persisted channel timer** into both surfaces: header
  indicator and Contact/Group Info `SelectedTimerOption` (load current
  value; refresh on `ExpirationTimerUpdate` ingress).
- **Apply immediately on dropdown selection** in Contact/Group Info
  (remove the separate `Apply Timer` button so it matches `Mute
  notifications` directly below it).
- **Signal-style expiration:** when a message's disappearing timer hits 0
  in `TickExpirations()`, **remove it from the transcript** (vanish
  completely) rather than turning it into a `"This message was deleted"`
  tombstone.
- Then delete the composer cycle button + its VM surface.
- Optionally make the header indicator open Contact/Group Info.
- Verify a message sent after setting the timer actually gets
  `ExpiresAtUnixMs` and vanishes on schedule.

### A4. Small confirmed rendering/interaction bugs

- **Sidebar snippet stale on outbound sends (confirmed):**
  `ChatService.SendMessageAsync` does not publish
  `ChannelPayloadAppendedEvent` (only inbound `ChatPayloadHandler` and
  `SafetyNumberNoticeService` do). Sending a message updates the active
  transcript via `_reloadCoordinator`, but `ConversationStateService`
  never reloads — leaving the sidebar snippet and recency order frozen on
  the last inbound message. Publish the event on outbound send/edit/delete
  once `ChatService` gets `IEventPublisher` (with A2).
- **Dark-mode contrast bugs (confirmed from screenshots):**
  - Outgoing bubble hardcodes `Foreground="White"` on
    `AccentFillColorDefaultBrush` (pastel cyan `#4CC2FF` in Dark mode) —
    switch to `{DynamicResource TextOnAccentFillColorPrimaryBrush}` or a
    deeper Dark-mode bubble token in `ThemeDictionaries` (F1).
  - `Button.danger` (`Delete Contact`) uses light pastel pink
    `SystemFillColorCriticalBrush` with white text in Dark mode — fix
    foreground/background tokens in `CustomStyles.axaml`.
- **Relay header wrapping:** `ChatsSidebarView` wraps long relay URLs
  (`percolator://127.0.0.1:5100`) onto 2 lines — use single-line
  `TextTrimming="CharacterEllipsis"` + tooltip (and friendly name when
  available).
- **Double 🤝** on pending-introduction banner: `ChatView.axaml` ~127
  renders a 🤝 `TextBlock` and `ChatViewModel` ~1116 prepends `🤝 ` to
  `PendingIntroductionText`. Remove one.
- **Delivered vs. Read tick indistinguishable:** `DeliveryStatusToGlyphConverter`
  maps **both** `Delivered` and `Read` to `NerdGlyph.CheckAll` — only the
  brush differs (dim vs. bright), effectively invisible. Give Read a
  distinct affordance (e.g. filled/colored double-check).
- **Broken FontStyle binding:** `ChatView.axaml` ~328 binds
  `FontStyle="{Binding IsTombstone, Converter={x:Static StringConverters.IsNullOrEmpty}}"`
  — bool→bool converter feeding `FontStyle`; tombstone text is never
  italic. Needs a real bool→`FontStyle` converter.
- **ListBox selection highlight:** message `ListBox` (~290) has no
  `SelectionMode` — clicking a message paints a full-width selection bar
  behind the bubble. Resolved by the transcript rewrite (Slice F2:
  `ScrollViewer` + `ItemsRepeater` has no selection chrome).
- **Hardcoded route:** `SendMessageAsync`, `HandleAddReactionAsync`,
  `HandleDeleteMessageAsync` all hardcode `DeliveryRoute.RelayedOneToOne`
  for groups — works today only because `OutboundEgressPipeline` branches
  on `RecipientIdentityId.HasValue`. Pass the real route.
- **Safety-number banner gates sending (`SYS-KEY-CHANGE-TRUST-HALT`):**
  `ComposerGate.SafetyNumberChanged` actively disables sending in
  `ChatComposer` and presents an inline amber banner with a `[Review]`
  button opening `Contact Info` to acknowledge the rotated key.

### A5. Composer input bugs (all delivered via F3 — the rewrite carries the fixes)

- **Enter inserts newline instead of sending (confirmed):**
  `ChatComposer.axaml.cs` attaches `ComposerInput.KeyDown +=` and only
  sends when `SendMessageCommand.CanExecute(null)` — but `AcceptsReturn=True`
  means `TextBox` handles Enter internally (likely marks it handled before
  the instance handler sees it). Fix: attach via
  `AddHandler(KeyDownEvent, …, handledEventsToo: true)` or a tunneling
  handler. Then make send-on-Enter a **user setting** (default:
  Enter=send, Shift+Enter=newline).
- **Horizontal scrollbar makes text unreadable:** the composer `TextBox`
  has no `TextWrapping` — long lines scroll horizontally inside a
  `MaxHeight=100` box. Set `TextWrapping="Wrap"`.
- **No composer focus on chat switch:** `ComposerInput.Focus()` runs only
  in `Loaded` (`ChatComposer.axaml.cs`). VMs are LRU-cached, so switching
  back to a chat reuses the view with no `Loaded` → focus stays wherever
  it was. Re-focus when the active conversation changes.
- **No message-length affordance:** `ChatMessage.MaxContentLength =
  16_000` is enforced server-side as `CONTENT_TOO_LONG` → generic toast.
  Add a character counter / soft cap in the composer well before the
  protocol limit.

### A6. Load-path bugs

- **Double processing on open (verified):**
  `ChatReloadCoordinator.ReloadImmediateAsync` emits
  `_messagesLoaded.OnNext(messages)` **and** returns the list;
  `ChatViewModel` both subscribes `MessagesLoaded → OnMessagesLoaded` and
  calls `OnMessagesLoaded(msgs)` on the return — every open processes the
  batch twice (including `RefreshTransfersAndPendingIntroductionsAsync`).
- **UI-thread SQLite:** `ReloadImmediateAsync` calls `GetMessagesAsync`
  directly (no `OffUiThread`) — initial load runs the query on the UI
  thread, unlike the debounced path.
- **Fix:** single emission path (return-only or stream-only, not both) +
  `OffUiThread` the immediate query.

---

## Slice B — Layout & affordances (decided)

### B1. Direct vs. group sections split vertical space

**Current:** `ChatsSidebarView.axaml` Grid `Auto,*,Auto,4,Auto,*,Auto` —
two `*` sections + `GridSplitter`. Empty GROUPS still eats half the space.

**Verified context:**
- `IsDirectSectionExpanded`/`IsGroupsSectionExpanded` exist in
  `ChatsSidebarViewModel` (`= true`) but have **no UI toggle** — dead
  `IsVisible` bindings.
- Per-section **persisted drag-and-drop ordering** exists
  (`RelayChatOrderDto`: `DirectChannelIds`/`GroupChannelIds`,
  `DropConversationCommand`, `SidebarDragDropBehavior`).

**Decided — Option D+ (Slack/Discord/Element collapsible sections in a single `ScrollViewer`):**
- Drop the `GridSplitter` and `*`-sized split rows.
- Host both `DIRECT MESSAGES` and `GROUPS` inside a **single `ScrollViewer`**
  as `Auto`-sized collapsible `ItemsRepeater` sections with chevron toggle
  headers wired to `IsDirectSectionExpanded` / `IsGroupsSectionExpanded`.
- Empty or collapsed sections take only their header height, returning all
  remaining space to the other section while preserving persisted
  per-section drag-and-drop ordering.

### B2. Peer-name → inspector affordance is invisible

**Correction to earlier draft (verified):** the peer/group name IS already
a `<Button>` — `ChatView.axaml` ~23-31: `Padding="0"`,
`Command="{Binding OpenInspectorCommand}"`, tooltip "Open conversation
inspector" — containing the `ConversationTitle` `TextBlock`. It simply
has zero visual affordance. (`RootBundleName`/`PeersText` ~183/202 belong
to the swarm-transfers strip, not the header.)

**Decided — Unified 48px header + Slack pill + context-aware panel:**
- **Unify the two stacked top bars** (`MainWindow.axaml` ~62-89 and
  `ChatView.axaml` ~13-95 currently render the conversation name twice,
  eating ~90px of vertical height) into a single 48px header bar hosting:
  `[☰]` | clickable **Avatar + Name + subtle `⌄` chevron** pill
  (`Cursor="Hand"`, hover background, tooltip "View details") + `Relayed`
  badge | timer indicator + `Introduce Contact` | far-right **active-state
  panel toggle icon** (lit when open).
- **Rename "Inspector"** to context-aware titles: **`Contact Info`**
  (1:1), **`Group Info`** (Group), **`Relay Info`** (Relay).
- **Close panel on chat switch:** replace `MaybeTrackSelectedConversation`
  in `ProfileInspectorViewModel` so switching conversations closes the
  side panel cleanly.

---

## Slice C — Timestamp trust & timeline ordering (cross-layer; heavy)

**Findings (confirmed):**
- `ChatMessage` persists only `TimestampUnixMs` — the **sender's clock**.
  `ReceivedAtUtc` is captured on ingress but never stored; all ordering is
  `OrderByDescending(TimestampUnixMs)`.
- **The ordering input already exists on the wire:** the proto carries
  `enqueued_at_utc` **per envelope** (field 3, relay-stamped at queue
  time — `AuthenticatedRelayEndpoint` ~1007). `SealedEnvelopeUnwrapper`
  already passes `envelope.EnqueuedAtUtc` into
  `InboundEnvelope.ReceivedAtUtc` → `ChatPayloadHandler` sees it as
  `context.ReceivedAtUtc`. No transport changes needed — the fix is
  persistence + ordering.
- **All the places that must migrate together:**
  - `SqlChatMessageQueryService`: pagination cursor `beforeTimestampMs`
    and `OrderByDescending` — needs a deterministic tie-breaker for
    same-millisecond bursts.
  - `SqlConversationListQueryService`: `latestByChannel` /
    `lastActivityTimestamp`.
  - `ChatViewModel.OnMessagesLoaded` blindly `_messagesList.Add(vm)` —
    never inserts sorted, so delayed/out-of-order arrivals append at the
    bottom.
  - `ChatService.MarkAsReadAsync` bulk-marks with
    `TimestampUnixMs <=` — cross-clock (see A2).
  - `HandleReadReceiptAsync`/`HandleDeliveryReceiptAsync` filter
    `msg.AuthorId != context.SenderIdentityId` — in groups this matches
    *other members'* messages too (cross-peer clock comparison +
    misattributed read state).
- Signal's model for reference: `dateSent` (sender claim, display only) +
  `dateReceived` (authoritative); order by received, show sent as
  metadata.

**Proposed design:**
- Add a persisted receive-time field to `ChatMessage` (domain entity +
  direct SQLite schema update — no migration or backfill needed since
  there are no existing users). Primary candidate: relay `EnqueuedAtUtc`
  (already flowing as `context.ReceivedAtUtc`); fall back to local receive
  time for non-relay transports.
- Keep `TimestampUnixMs` as sender-sent for display only.
- Ordering: incoming sort by receive time, outgoing by send time; sorted
  insert in `OnMessagesLoaded`; deterministic tie-break.
- **Cursor as a value object (Lens 2):** once ordering is composite
  (sort key + tie-breaker), `beforeTimestampMs` stops being a naked
  `ulong` — encapsulate as a `MessagePageCursor` VO on the query port so
  callers can't construct malformed composite cursors. `ReceivedAtUnixMs`
  follows the existing `TimestampUnixMs` long-ms convention — do **not**
  introduce a parallel `DateTimeOffset` field.
- Re-evaluate read-receipt and mark-read `<=` comparisons.
- **Scope & ordering (decided — inside-out):** implemented **first** in
  Wave 1 (Domain → Apps.Chat → Infrastructure/SQLite) in its own clean
  commits before Desktop UI worktrees branch, so Desktop builds directly
  against the final ordering/cursor APIs with zero retrofits.

---

## Slice D — Missing features (all in scope; delivered via Slice F)

These are **not polish** — they're absent or broken features. Per user
decision, all are folded into this round, and — also per user decision —
they are delivered **through the component rewrite in Slice F** rather
than bolted onto the current `ChatView.axaml` (the duplicated
outgoing/incoming `StackPanel` trees + bare `ListBox` would fight every
one of these).

- **Zero auto-scroll / scroll memory / "N new messages" pill** →
  delivered by `ChatTranscriptView` scroll engine (F2).
- **Sending/Failed states unreachable** (VM only produces
  Sent/Delivered/Read ~337-339) → optimistic `Sending` → `Sent`/`Failed`
  transitions + retry affordance via bubble `:sending`/`:failed`
  pseudo-classes (F1) and VM state production.
- **No text selection/copy** → `SelectableTextBlock` body + right-click
  `MenuFlyout` in the bubble (F1).
- **100-message ceiling / no backward pagination** → near-top trigger +
  scroll anchoring in the transcript engine (F2), driving
  `LoadOlderMessagesAsync(beforeTimestampMs)`.
- **Attachments pipeline (decided — Option 2: 2-item `+` menu):**
  - Replace the single paperclip button with a **`+` menu** offering:
    1. **Attach Image / File (Encrypted via Relay)** — stages files in
       `ComposerAttachments`, uploads encrypted blobs via
       `IBlobStorageService` on send, and attaches `MediaAttachmentDto`
       to `SendMessageCommand` (zero IP disclosure, works offline/async).
    2. **Direct P2P File Transfer… (Large files, reveals IP)** — triggers
       `SendFileCommand` with explicit IP-disclosure notice.
  - **P2P IP-disclosure opt-out (Lens 3 finding):**
    `HAZ-DIRECT-TRANSFER-IP-DISCLOSURE` names **"pre-transfer disclosure
    notice"** as the control achieving `S3/L2` residual. A skippable modal
    dilutes a named control — the persistent `"reveals IP"` menu sublabel
    partially satisfies it, but if the opt-out ships, **amend
    `RiskRegister.md`** to record the control as "informed consent,
    persisted until revoked" (consent to peer A's IP exposure doesn't
    generalize to new counterparties — that's the argument for keeping
    the modal, or at least re-noticing per-peer/per-session).
  - **Attachment metadata sanitization (Lens 3 — required):**
    `HAZ-PAYLOAD-METADATA-EXPOSURE`'s named control is stripping
    EXIF/IPTC/XMP/GPS **before** chunking + encryption — the relayed
    upload path must sanitize image/video metadata client-side.
  - **Blob resource limits (Lens 3 — required):** under
    `HAZ-INGRESS-RESOURCE-EXHAUSTION`, enforce a max attachment/avatar
    size and blob TTL on the upload path (`IBlobStorageService` may
    already enforce some — verify and surface the limit in the picker UI).
  - **Inbound rendering (decided — on-demand Click-to-Download card):**
    - **No automatic fetch on ingress** — `ChatPayloadHandler` stays
      untouched (zero passive network traffic, zero decompression-bomb
      exposure while scrolling).
    - `ChatMessageBubble` renders an attachment card
      (`📎 filename.png · 1.2 MB` + `Download` button).
    - Download invokes `IBlobStorageService` (fetch + AEAD decrypt +
      SHA-256 verification) and writes to a user-picked `Save As…`
      location; consent prompt only when `RelayEndpointUri` is an
      unlinked relay (`SYS-UNTRUSTED-ENDPOINT-CONSENT`).
    - Send *and* receive work end-to-end between two Desktop instances
      at ~1/3 the complexity of auto-fetch + inline image decode +
      thumbnail caching.
- **Edit/reply/mentions/link-preview unwired** (`EditMessageAsync`,
  `ReplyContext`/`Mentions`/`LinkPreview` all `null` ~698-700) → bubble
  reply-quote/edited-badge/link-preview slots + composer context banner
  + @-mention completion (F1/F3).
- **Not covered by the rewrite:**
  - **LRU eviction kills transfers:** `SessionScopeFactory` caps at
    `MaxCachedScopes = 5`; eviction → `Dispose()` →
    `TeardownTransfersOnLock()` cancels in-flight/seeding transfers.
    Needs a transfer-survival policy (decouple transfer ownership from
    the cached VM scope).
  - **Group admin & avatar gaps:**
    - Wire `ChangeGroupMemberRoleCommand` in `Group Info` (`ProfileInspectorView`)
      mirroring **Signal's flat admin model** (all admins have equal
      permissions): **promoting members to Admin**, **demoting or removing
      other admins**, and **demoting self from Admin** (blocked/disabled
      when the local user is the **last remaining admin**, i.e.
      `adminCount == 1`). **Enforcement must live in `GroupChannel`/
      `GroupLifecycleService`** (last-admin rule + admin authorization
      checks in the domain aggregate) — UI `IsEnabled` gating is cosmetic
      only (Lens 3 anti-impersonation).
    - **Group profiles (Signal GV2 parity — avatar + description):**
      - Replace the generic blue router icon in the sidebar with
        `PeerAvatar` (deterministic identicon fallback when no avatar is
        set).
      - Support **group avatar** (image picker) and optional **group
        description** during **Group Creation** and editable by admins in
        **Group Info**.
      - End-to-end encrypted with the group master key (`LocalBlobKey` /
        `zkGroupCrypto`) and synced via relay-hosted encrypted blobs +
        `RelayMutationDelta` (so the relay never sees plaintext group
        name, description, or avatar).
      - **Model as value objects (Lens 2):** `GroupAvatar` (encrypted
        blob reference + content metadata) and `GroupDescription`
        (validated length/charset) — no naked `byte[]`/`string` on
        `GroupChannel` or in `GroupCommands`.
      - *Execution order (inside-out):* Wave 1 lands the Domain /
        Apps.Chat / SQLite / Relay / Simulator group-profile mutation
        first; Wave 2 Desktop UI builds `PeerAvatar` + image picker +
        description editor directly against the real backend APIs.

---

## Slice F — Chat surface component rewrite (Avalonia 12.2.2 + FluentAvalonia 3.1.0)

User-authored blueprint; all load-bearing claims verified against the
worktree (package versions in `Percolator.Desktop.csproj`,
`Emoji.Create` single-grapheme/≤32 validation,
`FiraCodeNerdFontMono-Regular.ttf` bundled, spec tags present).

### F1. `ChatMessageBubble` — unified `TemplatedControl` + `ControlTheme`

Replace the duplicated outgoing/incoming `StackPanel` trees with a single
`ChatMessageBubble : TemplatedControl` styled via `<ControlTheme>` in
`Features/Chats/Themes/ChatMessageBubble.axaml` (respecting
[STYLE-001]–[STYLE-007]).

- **Pseudo-classes instead of duplicated XAML:** `:outgoing`/`:incoming`,
  `:continuation` (grouped within 5m), `:tombstone`, `:failed`,
  `:sending`, `:edited`, `:has-reactions`, `:pointerover`. Flip
  alignment, bubble background (ThemeDictionaries for Light/Dark),
  corner radii (tight tail radius; Signal/iMessage cluster rounding for
  first/middle/last in a sender group), and foreground via
  `^:outgoing`/`^:incoming` selectors — zero XAML duplication.
- **Discord-style avatar placement:** top-align the incoming avatar on
  the **first** message of a sender cluster alongside the author name
  (fixing the current misaligned bottom-aligned avatar on the first row).
- **Selectable text + rich slots:** `SelectableTextBlock` with
  `TextWrapping="Wrap"` for the body (natural highlight/copy), plus a
  right-click `MenuFlyout` (Copy, Reply, Edit, React, Delete). Reserved
  `IsVisible`-bound template slots: reply-quote card (clickable, jumps/
  highlights parent), attachments card, link-preview card, edited badge,
  expiration countdown, failed-send retry button (`:failed`).
- **Floating hover action bar:** compact pill (Quick-React 😊, Reply ↩,
  More ⋯ / Edit / Delete) shown only on `:pointerover` of the row, hidden
  when `:tombstone`, beside the bubble — eliminates the always-visible
  🗑/+😀 clutter.
- **Reaction chips (`ReactionChip` style class):** `:reacted`
  pseudo-class (accent tint + border when `HasReactedByCurrentUser`)
  instead of inline `Background` ([STYLE-002]); tooltip listing reactor
  names; click toggles add/remove (wires Slice A1).
- **Delivery ticks:** move out of the `Opacity="0.8"` container; give
  Read a clearly distinct visual (accent-bright/filled double-check in
  ThemeDictionaries); descriptive tooltips (Sending…, Sent, Delivered,
  Read, Failed — click to retry). Fixes A4's indistinguishable
  Delivered/Read glyphs.

### F2. `ChatTranscriptView` — virtualized bubble list + scroll engine

Replace the bare `ListBox` with a dedicated `UserControl` owning all
imperative scroll mechanics in code-behind ([CB-001], [CB-004]).

- **Container:** `ScrollViewer` + `ItemsRepeater` with `StackLayout`
  ([VIEW-005] sanctions `ItemsRepeater`) — clean virtualization, zero
  selection chrome, heterogeneous rows via `DataTemplateSelector`
  (MessageRow, DateSeparatorRow, UnreadDividerRow, LoadMoreHeaderRow).
  `ListBox` is rejected: selection state, focus-stealing containers,
  awkward heterogeneous rows.
- **Sticky-bottom scroll engine** (code-behind):
  - Track `IsPinnedToBottom` (within ~48px of extent bottom).
  - Conversation open/switch: jump to bottom (or restore saved offset /
    unread divider — expectation: re-opening lands at latest).
  - Own send: always scroll to bottom.
  - Incoming while pinned: smooth auto-scroll; while scrolled up:
    preserve viewport + increment floating "N new messages ↓" pill
    anchored bottom-right.
  - Window resize / composer growth while pinned: stay pinned so the
    composer never covers the last message.
  - Near-top: trigger `LoadOlderMessagesAsync(beforeTimestampMs)` and
    anchor the offset (`newOffset = oldOffset + ΔextentHeight`) so
    prepending history doesn't jerk the viewport.
- **Read-receipt hook:** expose `TailVisibleChanged` /
  `MarkVisibleTailReadCommand` firing when `IsPinnedToBottom &&
  MainWindow.IsActive` — powers Slice A2 without leaking pixel
  coordinates into the VM ([CB-008]).

### F3. `ChatComposer` — rewrite as a unified composer card

Replace the flat 4-column `Grid` with a single rounded card
(Discord/Signal/Slack pattern), top-to-bottom:

- **Context banner (collapsible):** reply state ("Replying to Alice:
  …" [✕]), edit state ("Editing message" [✕]), or disabled reason
  ("Waiting for peer to accept…" / "Review safety number before sending
  [Review]").
- **Attachment strip (collapsible):** pending file/media chips once
  wired + drag-and-drop overlay zone.
- **Input row:** `[+]` 2-item attachment menu (*Attach Image / File
  (Encrypted via Relay)* vs. *Direct P2P File Transfer… (reveals IP)*) |
  auto-growing wrapped `TextBox` (`TextWrapping="Wrap"`,
  `AcceptsReturn="True"`, `MaxHeight=140`, vertical scrollbar past max) |
  `[😊 Emoji]` | `[Send icon button]`.
- **Keyboard & focus (fixes A5):** tunneling handler
  (`AddHandler(KeyDownEvent, …, RoutingStrategies.Tunnel)`) so Enter is
  intercepted before `TextBox` inserts a newline when SendOnEnter is on;
  `e.Handled = true` on empty Enter to block blank lines; Shift+Enter
  always newline; optional Up-Arrow-on-empty → quick-edit last message;
  re-focus `ComposerInput` on `DataContextChanged`, not just `Loaded`
  (fixes the LRU-cached VM focus loss).
- **Length indicator:** subtle counter (`14,200 / 16,000`) only past
  ~80% of `ChatMessage.MaxContentLength`, warning/critical near cap.

### F4. `EmojiPickerFlyout` — searchable emoji + Nerd Font glyphs

Replaces `ReactionPickerFlyout` (which has no dismiss logic — A1) for
both message reactions and composer insertion.

- **Two entry points, one control:** reaction pick (toggle + auto-
  dismiss) and composer insert at `ComposerInput.CaretIndex`. 6-emoji
  quick-react bar on the hover toolbar + `+` opens the full picker.
- **Search & data model (decided — curated, not generated):** embedded
  `Assets/Data/emoji-catalog.json` `{ glyph, name, shortcodes[],
  keywords[], category, isNerdGlyph }`:
  - **~250–350 curated Unicode entries** across 7 categories (Smileys &
    Emotion, Gestures & People, Hearts & Reactions, Tech & Objects,
    Symbols & Flags, Nature, Food & Drink) — covers ~99% of real usage,
    ~25–35 KB, trivial to review.
  - **~80–120 curated Nerd Font glyphs** (nf-md-rocket/-bug/-fire/
    -shield/-lock/-key/-terminal/-git/-server/-check_decagram,
    nf-fa-skull/-bolt/-coffee/-code, nf-cod-beaker …) with intuitive
    keywords ("ship", "bug", "lgtm", "coffee"). **Verify every codepoint
    against the bundled `FiraCodeNerdFontMono-Regular.ttf` cmap** via a
    one-off script (matching `NerdGlyph.cs` convention) — zero tofu.
  - **Guardrail test:** every catalog entry must pass
    `Emoji.Create(entry.Glyph).IsSuccess` (single grapheme, ≤32 chars)
    in `EmojiPickerViewModelTests`.
- **Search UX:** substring/prefix match across name/shortcodes/keywords,
  ~50ms debounce, arrow-key nav + Enter to pick + Escape to dismiss.
- **Recents:** persist top ~16–24 picks per persona in
  `IDesktopSettingsRepository`.
- **Performance:** virtualized `ItemsRepeater` + `UniformGridLayout`
  (~8 cols × 36px tiles) — not a `WrapPanel` of 1,500 buttons (200–500ms
  open lag).
- **Font fallback:** Nerd glyphs live in Unicode PUA
  (U+E000–U+F8FF, U+F0000–U+FFFFD). Any `TextBlock`/`SelectableTextBlock`/
  `TextBox`/chip displaying them needs a composite `FontFamily` appending
  `avares://Percolator.Desktop/Assets/Fonts#FiraCode Nerd Font Mono` —
  otherwise □ tofu.
- **Cross-client trade-off (document):** Nerd glyphs render crisp +
  theme-adaptive inside Desktop, but appear as □ in other apps/clients
  without a Nerd Font — keep them in a clearly labeled "Nerd / Dev" tab
  so the expectation is obvious.

---

## Slice E — Remaining polish candidates (not covered by Slice F)

- Empty/edge states: no conversation, empty conversation, relay
  disconnected.
- Date separators / sender-group spacing density (heterogeneous row
  types exist in F2 — tune density/separator style there).
- Accessibility: contrast, keyboard nav of the message list, focus
  states.
- Send-on-Enter user setting placement (default Enter=send,
  Shift+Enter=newline — wire the setting itself; F3 consumes it).

---

### Working notes

- Work **inside-out** along Onion Architecture boundaries (Domain →
  Application / Apps.Chat → Infrastructure / SQLite / Relay → Simulator →
  Desktop) so outer layers build directly against real, tested inner APIs
  with no throwaway stubs or late retrofits.
- Verify each slice with unit/integration tests in its owning test project
  (`Percolator.Domain.Tests`, `Percolator.Apps.Chat.Tests`,
  `Percolator.Infrastructure.Tests` — SQLite suites live here,
  `Percolator.Simulator.Tests`, `Percolator.Desktop.Tests`) before
  merging each worktree.

### Test design matrix (Lens 4 — observable outcomes only)

Per-slice high-value cases; all assert domain outcomes/state, never
private members, mock invocation counts, or serialized formatting.

- **A1 reactions:** toggle dispatches `RemoveReactionCommand` when the
  reactor is in the group → group count decrements, `:reacted` clears,
  chip disappears at zero (VM + `ChatMessage` aggregate).
- **A2 unread/read-receipts:** mark-read clears `UnreadCount` in the
  conversation-list read model AND publishes the reload trigger;
  `ReadReceiptPolicy.LocalOnly` marks locally without a receipt payload;
  reciprocity caps display status at `Delivered`; a group read receipt
  marks **only the local owner's** outgoing messages (handler matrix:
  own-vs-other author × direct-vs-group).
- **A3 timer/expiration:** inspector loads the persisted channel timer
  (not null); apply-on-select persists + emits `ExpirationTimerUpdate`;
  `TickExpirations()` removes an expired message from the transcript
  (state assertion — no tombstone row remains).
- **A4 converters/routing:** `Read`/`Delivered` map to distinct glyphs;
  `IsTombstone` → `FontStyle.Italic`; outbound group send carries the
  real `DeliveryRoute`; sidebar snippet refreshes on the outbound
  `ChannelPayloadAppendedEvent`.
- **A5 composer:** tunneling Enter → send invoked, newline not inserted;
  Shift+Enter → newline; empty Enter → no-op; `DataContextChanged` →
  focus re-requested; counter appears only past the 80% threshold.
- **A6 load path:** one emission path → `OnMessagesLoaded` runs once per
  open; immediate reload executes off the UI thread.
- **Slice C ordering:** outbound/inbound mix sorts by
  (received|sent)-time deterministically, including same-ms bursts
  (tie-break); `MessagePageCursor` round-trips page boundaries without
  dupes/skips; peer clock skew no longer reorders history; mark-read
  bulk comparison uses the new ordering input.
- **Slice D admin:** `ChangeGroupMemberRole` domain matrix — non-admin
  actor rejected; last-admin self-demotion rejected; admin→member and
  member→admin transitions persist; attachment upload tolerates a single
  blob failure without aborting the send (fault tolerance);
  EXIF/metadata sanitization strips GPS prior to encrypt.
- **F2 scroll engine:** pinned→auto-scroll on append; unpinned→position
  preserved + pill increments; near-top load prepends without viewport
  jump (headless or seam-tested via extracted scroll-state helper).
- **F4 picker:** search matches name/shortcode/keyword; recents persist
  per persona; Nerd glyphs pass `Emoji.Create` validation (PUA single
  codepoint).
- **Bans:** no exact mock-invocation-count assertions (idempotency
  paths excepted); no JSON/string-format asserts; no private-member
  tests — internals covered via `InternalsVisibleTo` facades.
- Keep inner-ring/cross-layer commits separate from pure-UI commits for
  clean commit-by-commit PR review.

---

## Parallel Execution Plan (Inside-Out: Subagents + Worktrees)

To keep a large AI-authored PR conflict-free and reviewable commit-by-commit,
execute **inside-out** in 4 waves branching from `polish/desktop-ux`:

### Wave 0 — Gate Unlock & Inner-Ring Contracts (Coordinator, serial on `polish/desktop-ux`)
- Complete Refinement Lenses 1–5 to unlock the Implementation Gate.
- Lock shared domain/application event & DTO contracts so Wave 1 worktrees
  have zero overlapping edits (`ChannelMessagesReadEvent`,
  `GroupProfile` value objects/DTOs, `ReceivedAtUnixMs` contract).

### Wave 1 — Inner Ring: Domain, Apps.Chat, Infrastructure/SQLite, Relay & Simulator (3 file-disjoint vertical worktrees off Wave 0)
All inner-ring work lands and passes tests *before* any Desktop UI worktree
starts:
1. `wt-messaging-core` (**Slice C + A2/A3/A4 Messaging Core** — sole owner of `ChatService.cs`):
   - `ChatMessage.ReceivedAtUnixMs` (Domain), `ChatPayloadHandler`
     (persist `context.ReceivedAtUtc`, fix group `HandleReadReceiptAsync`
     to only mark local owner's outgoing messages), `SqlChatMessageQueryService`
     (cursor + deterministic tie-breaker), `SqlConversationListQueryService`.
   - `ChatService` + `IEventPublisher`: `MarkAsReadAsync` ordering +
     `ReadReceiptPolicy` enum + `ChannelMessagesReadEvent` (A2); outbound
     `ChannelPayloadAppendedEvent` on send/edit/delete (stale sidebar
     snippet, A4); persisted channel disappearing timer query +
     `ExpirationTimerUpdate` event (A3).
2. `wt-group-profiles` (**Slice D — `Features/Groups/` Signal GV2 Profiles**):
   - Encrypted group avatar blob + optional description on `GroupChannel`,
     `GroupCommands`, `GroupLifecycleService`, `RelayMutationDelta` (and
     relay/proto if needed), `GroupMemberQueryService`/read models, plus
     `Percolator.Simulator` (`PersonaNodeFacade`) parity.
3. `wt-media-attachments` (**Slice D — `Features/Media/` Relayed Attachments**):
   - Composable `IRelayedAttachmentUploadService` / workflow over
     `IBlobStorageService` that encrypts/uploads staged files and produces
     `MediaAttachmentDto` (zero overlap with `ChatService.cs`).

*Wave 1 Merge Step (coordinator on `polish/desktop-ux`):* merge the 3
branches sequentially (no migration files or backfills needed — direct
schema updates only) and run `Percolator.Domain.Tests`,
`Percolator.Apps.Chat.Tests`, and `Percolator.Infrastructure.Tests` (the
SQLite suites).

### Wave 2 — Outer Ring (Desktop): UI Contract Freeze + 6 Parallel UI Worktrees
First, coordinator lands a tiny **Desktop UI Contract commit** on
`polish/desktop-ux` (shared tokens in `Spacing.axaml`, `App.axaml` theme
hooks, `IChatTranscriptItem` row union, new `ChatMessageModel`/
`ChatMessageViewModel` commands/properties, `IEmojiCatalogService`).

Then branch **6 file-disjoint worktrees** off that commit, all targeting the
real Wave 1 APIs:
1. `wt-desktop-chat-services`: `ChatReloadCoordinator` single-emit +
   `OffUiThread` (A6), `SessionScopeFactory` LRU transfer survival (D),
   `ConversationStateService` subscription to `ChannelMessagesReadEvent` (A2).
2. `wt-emoji-picker`: F4 (`EmojiPickerFlyout`, `EmojiPickerViewModel`,
   CLDR + curated Nerd Font catalog, search, recents, headless tests).
3. `wt-chat-bubble`: F1 + A4 (`ChatMessageBubble` `TemplatedControl` +
   `ControlTheme` + `ThemeDictionaries`, Discord-style top-aligned avatar,
   `ReactionChip`, hover toolbar, `SelectableTextBlock`, distinct Read tick,
   tombstone `FontStyle`, Dark-mode contrast fix).
4. `wt-chat-transcript`: F2 (`ChatTranscriptView` `ScrollViewer` +
   `ItemsRepeater`, sticky-bottom scroll engine, near-top pagination +
   offset anchor, `"N new messages ↓"` pill, `TailVisibleChanged`).
5. `wt-chat-composer`: F3 + A5 (unified composer card, 2-item `+` menu
   wired to Wave 1 relayed blob upload + P2P transfer with *"Do not notify
   me again"* opt-out, tunneling Enter/Shift+Enter, wrap, focus on
   `DataContextChanged`, context banner, char counter, `SendOnEnter` setting).
6. `wt-sidebar-inspector`: B1 (single-`ScrollViewer` collapsible sections,
   relay URL truncation, `PeerAvatar` group avatars), A3 UI (apply-on-select
   timer), B2/D (`Contact Info`/`Group Info`/`Relay Info` rename,
   close-on-chat-switch, Signal-parity admin controls via
   `ChangeGroupMemberRoleCommand`, real Wave 1 Group Profile avatar/
   description in `Group Info` & `GroupCreationDialog`, Dark-mode
   `Button.danger` fix).

### Wave 3 — Desktop Shell & Chat Integration (1 worktree off merged Wave 2)
- `wt-chat-integration`: rewrite `ChatView.axaml` (~150 lines), unify the
  48px header across `MainWindow.axaml` + `ChatView.axaml` (B2), wire
  `ChatViewModel.cs` (A1 reaction toggle + toasts, A2 `MarkAsReadAsync` +
  mutual reciprocity, A3 persisted header timer + Signal-style expiration
  vanish, A4 real `DeliveryRoute` + safety-number gating, Slice C
  sorted-insert in `OnMessagesLoaded`, D optimistic `Sending`/`Failed` +
  retry + reply/edit/mentions/link-preview, E empty states), and delete
  obsolete `ReactionPickerFlyout.*`.

### Wave 4 — Verification Gate (Verifier subagent on `polish/desktop-ux`)
- Full solution build + all test suites (`Domain`, `Apps.Chat`,
  `Infrastructure.Sqlite`, `Simulator`, `Desktop.Tests` including
  `SourceIntegrityTests`, `DesktopArchitectureBoundaryTests`,
  `DesktopContainerAndViewSmokeTests`).
- Spec compliance audit against `View.spec.md`, `Style.spec.md`,
  `CodeBehind.spec.md`, and `ViewModel.spec.md`.


---

## Wave 5 — Live-App QA Findings (Post-Wave-4 Fixes)

Defects observed during live manual testing on `polish/desktop-ux` after Wave 4:

1. **Unread badge does not clear on window re-focus (A2 regression):**
   - **Repro:** unfocus Desktop window → receive DM in the currently open
     conversation → click the Desktop window to focus it → unread badge
     stays non-zero.
   - **Investigate & fix:** trace `ChatTranscriptView.OnTopLevelWindowActivated`
     → `TryMarkTailReadIfPinned()` → `MarkTailReadCommand` →
     `ChatService.MarkAsReadAsync` → `ChannelMessagesReadEvent` →
     `ConversationStateService` reload → `PushRelayUnreadCounts` (check
     whether `Window.Activated` fires before `IsActive` flips `true`,
     whether `MarkTailReadCommand` skips due to stale tail ID, or whether
     `ConversationStateService` misses the event).
2. **Hover `😊` emoji picker button does nothing (confirmed root cause):**
   - `ChatMessageBubble.OnQuickReactClick` raises
     `ReactionPickerRequestedEvent` with `source = _quickReact`. Avalonia
     re-targets `RoutedEventArgs.Source` to `TemplatedParent`
     (`ChatMessageBubble`) when bubbling out of a `ControlTemplate`, so
     `ChatTranscriptView.OnBubbleReactionPickerRequested` (`~L461`) calls
     `anchor.FindAncestorOfType<ChatMessageBubble>()` (`includeSelf: false`
     by default) → returns `null` and silently exits.
   - **Fix:** `var bubble = anchor as ChatMessageBubble ??
     anchor.FindAncestorOfType<ChatMessageBubble>();` and anchor the flyout
     at `bubble.QuickReactPart ?? anchor`. Add a headless test clicking
     `PART_QuickReact` and asserting the flyout opens.
3. **Hover pill covers short bubble text:**
   - `PART_HoverPill` overlaid inside `PART_BubbleRow` (`Margin="0,-14,6,0"`)
     sits directly over the author name and text on short bubbles (e.g.,
     `"from sparrow"`).
   - **Fix:** place `PART_HoverPill` adjacent to `PART_Bubble` (right of
     incoming, left of outgoing) using `Opacity="0"` /
     `IsHitTestVisible="False"` when unhovered so it never shifts layout
     and never obscures bubble text.
4. **Nerd Font glyphs render as `□` tofu in sidebar snippets:**
   - `ChatsSidebarView.axaml` `LastMessageSnippet` `TextBlock` is missing
     `FontFamily="{DynamicResource ChatGlyphFallbackFamily}"` (bubbles
     render `</>` cleanly; sidebar shows `□`).
5. **Delivery tick renders a capsule/pill button fill behind the checkmark:**
   - `PART_DeliveryTick` (`<Button Classes="plain">`) inherits a subtle
     Fluent button fill (looks like a tiny white capsule in Light Mode).
     Apply a transparent, borderless style class so only the glyph renders.
6. **Relay sidebar header duplicates and wraps the URL:**
   - When the relay has no friendly alias (`DisplayName == Endpoint`),
     `ChatsSidebarView` renders the URL twice (bold wrapped 2-line title +
     identical subtitle below). Hide the subtitle when equal to the title
     and enforce single-line `TextTrimming="CharacterEllipsis"` on the title.
7. **`DIRECT MESSAGES` / `GROUPS` headers styled as bright accent pills:**
   - Restyle the collapsible section header toggles as quiet, subtle
     section headers (`Classes="subtle"` / transparent background) rather
     than bright accent primary buttons.
8. **`"Load older messages"` & `"1 unread messages"` edge cases:**
   - `"Load older messages"` appears on a 2-message conversation before
     initial page size `< 100` clears `HasOlderMessages` (default to `false`
     until a full page is returned).
   - Fix singular/plural grammar (`"1 unread message"` vs. `"N unread
     messages"`) and clear the unread divider once the user reads/replies.

---

## Wave 5.1 — Hover Pill Adjacent Placement (Finding #3)

### Current anatomy (ChatMessageBubble.axaml)

- Outer template `Grid` is `[Auto,*]`: `PART_AvatarSlot` in col0
  (`IsVisible="{Binding !IsOutgoing}"` — incoming only) and `PART_Column`
  (`StackPanel`) in col1 holding `PART_AuthorHeader`, `PART_BubbleRow`,
  `PART_FailedRow`, `PART_Reactions`. `PART_Column` is Left-aligned
  incoming / Right-aligned outgoing inside the `*` cell.
- `PART_BubbleRow` is a single-cell `Grid` (auto width, `HorizontalAlignment`
  Left incoming / Right outgoing). Both `PART_Bubble` and `PART_HoverPill`
  occupy the same cell, so the pill **overlays** the bubble surface.
- Pill placement today: `VerticalAlignment="Top"`, `Margin="0,-14,6,0"`
  (incoming, right-aligned) / `Margin="6,-14,0,0"` (outgoing, left-aligned).
  The −14 top margin hangs the ~96–105px pill (three 32–34px glyph buttons:
  😊 ↩ ⋯) across the row's top — overlapping `PART_AuthorHeader` (which sits
  directly above the row) AND the bubble's first text line on short bubbles.
- Visibility state machine via `IsVisible`: hidden baseline; shown on
  `^:pointerover` or `^:flyout-open`; force-hidden on `:tombstone`/`:sending`.
- The CONTROL already sets `Background="Transparent"` (theme setter, ~L43)
  so the entire row hit-tests and `:pointerover` spans the full transcript
  width — this is what keeps the pill shown while hovering empty row space
  today, and it also covers any adjacent pill slot for free.

### Target design: measured adjacent slot (no overlay, no layout shift)

Give `PART_BubbleRow` two auto columns and place the pill in the empty
horizontal space beside the bubble:

- Incoming: `[bubble col0][pill col1]` — row is left-aligned; the pill slot
  sits in empty transcript space right of the bubble; bubble's left edge
  never moves.
- Outgoing: `[pill col0][bubble col1]` — row is right-aligned; the pill slot
  sits in empty transcript space left of the bubble; bubble's right edge
  never moves.

The pill column stays **reserved** — visibility toggles `Opacity` +
`IsHitTestVisible`, not `IsVisible`:

- With `IsVisible`-collapse, hovering a long wrapped message at narrow
  transcript widths (inspector open, `MinWidth=800`) injects ~105px into the
  row → the bubble's auto column shrinks → text re-wraps taller → the
  transcript **jumps vertically under the cursor**.
- With the reserved slot, the bubble wraps once to fit beside the ~105px
  gutter and never re-wraps on hover. Cost: a permanent ~105px gutter per
  row (empty space where the pill will appear) — accepted as the price of a
  stable layout.

[STYLE-002] **No inline `Grid.Column` on the template elements** —
`Grid.Column="0"` in markup assigns `LocalValue` (priority 0), which blocks
ALL style setters (`StyleTrigger`=1, `Style`=3) — the `^:outgoing` flip would
silently never apply. Incoming defaults must live in the baseline
`^ /template/` rules so `^:outgoing` overrides them.

### Template diff

```xml
<!-- NO Grid.Column on either element — see [STYLE-002] above. -->
<Grid Name="PART_BubbleRow" ColumnDefinitions="Auto,Auto">
    <Border Name="PART_Bubble" ... />
    <Border Name="PART_HoverPill" ... VerticalAlignment="Top" ... />
</Grid>
```

### Style diff (lines ~438-458)

- `^ /template/ Border#PART_Bubble` — add `Grid.Column=0` (baseline so
  `:outgoing` can override; element has NO inline column — [STYLE-002]).
- `^:outgoing /template/ Border#PART_Bubble` — add `Grid.Column=1`.
- `^ /template/ Border#PART_HoverPill` — `Grid.Column=1`;
  `Opacity=0` + `IsHitTestVisible=False` replaces the `IsVisible=False`
  baseline (reserved-slot model); `HorizontalAlignment="Left"`;
  `Margin="4,0,0,0"` (side gap only — `VerticalAlignment="Top"` already puts
  the pill flush with the bubble's top edge; the −14 float goes away).
- `^:outgoing /template/ Border#PART_HoverPill` — `Grid.Column=0`,
  `HorizontalAlignment="Right"`, `Margin="0,0,4,0"`.
- `^:pointerover` / `^:flyout-open` — `Opacity=1` + `IsHitTestVisible=True`
  (replacing `IsVisible=True`).
- `^:tombstone` / `^:sending` — `Opacity=0` + `IsHitTestVisible=False`
  (explicit reset; keep these AFTER the show rules so they win when a
  hovered message transitions state). Do NOT use `IsVisible=False` here —
  collapsing the slot on state transition would re-wrap the bubble exactly
  like the defect being avoided.

### Why adjacent over alternatives

- **Overlay moved fully above the bubble** (`Margin="0,-32,…"`): the pill
  covers the *previous* row's bottom edge instead — same defect class,
  different victim; also breaks on the first row (clipped at transcript top).
- **Absolute overlay in empty space** (negative margins to escape the cell):
  adjacent position depends on bubble width — not expressible without a
  measured slot or code-behind bounds math. Column placement gets it for free.
- **Column-collapse via `IsVisible`**: zero gutter, but hovering a wide
  message at narrow transcript widths injects ~105px into the row — the
  bubble re-wraps taller and the transcript jumps vertically. Rejected in
  favor of the reserved slot (permanent ~105px gutter, zero jump).

### Edge cases

- **Pointer transit**: `IsPointerOver` is set by `PointerEntered` bubbling
  through visual ancestors; the margin gap between bubble and pill would be
  dead hit-test space at the *row* level — but the CONTROL-level
  `Background="Transparent"` (~L43) hit-tests the control's full bounds, so
  the gap and the pill's adjacent slot keep `:pointerover` alive. No
  additional background on `PART_BubbleRow` needed (verified: the control
  stretches to the transcript row width, so its rect covers the empty space).
- **Hover region is unchanged**: today's transparent control background
  already makes the whole row hoverable — the adjacent pill doesn't widen
  or shrink that region, it just moves where the pill renders inside it.
- **Reserved-slot cost**: every row reserves ~105px beside the bubble —
  visible as a blank gutter on narrow panes. Accepted: predictable width is
  preferable to a hover-triggered re-wrap (see alternatives).
- **Flyout anchoring**: `IsHitTestVisible` + `Opacity` (not `IsVisible`)
  keep the pill measured while `:flyout-open` holds — anchors stay valid.
- **Narrow viewport**: reserved slot means the bubble's max width is
  `pane − ~105px` permanently (e.g. ~295px in a 400px transcript). This is
  the trade-off; it does NOT re-wrap on hover.
- **Opacity vs hit-test**: `Opacity=0` leaves the pill rendered-but-clear —
  `IsHitTestVisible=False` must accompany it or the invisible pill would
  swallow clicks intended for the bubble's right edge / row context menu.
- **Hover pill over reactions row**: pill sits beside the bubble, not over
  `PART_Reactions` (reactions live below `PART_BubbleRow`, unaffected).
- **Hit testing**: no more occlusion of bubble text; text selection across
  the author header works while hovered.

### Verification

- Extend `ViewRealizationSmokeTests` / mixed-row test: force `:pointerover`
  on a realized bubble via `bubble.PseudoClasses.Add(":pointerover")`
  (`IPseudoClasses.Add` is public API — verified against Avalonia 12.2.2),
  run a layout pass, then assert:
  (a) `PART_HoverPill.Opacity` flips 0→1 and `IsHitTestVisible` flips F→T;
  (b) its `Bounds`/`TranslatePoint` rect does not intersect `PART_Bubble`'s
      visual rect (adjacent, not overlaid);
  (c) `PART_BubbleRow.Bounds.Width` is identical before and after the
      pointerover toggle (reserved slot — proves no re-wrap/jump);
  (d) `PART_Bubble.Grid.GetColumn(bubble)` is 0 incoming / 1 outgoing —
      catches a [STYLE-002] LocalValue regression where `:outgoing` can't
      override an inline column.
- Manual: short incoming + outgoing bubbles ("hi"), hover — pill appears
  beside the bubble; sweep pointer bubble→gap→pill (no flicker — the
  control-level transparent background keeps `:pointerover` alive); react /
  reply / more flyouts still anchor; tombstoned and sending states keep the
  pill hidden; pill never overlaps text.
