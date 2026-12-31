# Group Polish Plan — Reactive Group Profile Surfaces

Branch: `polish/group-ux` (worktree `group-polish`, forked from `main` @ `238349f5`)

## Goal

Make group surfaces reactive to profile changes the same way direct chats are:

1. Sidebar group list updates title + avatar on local *and* inbound group profile edits.
2. Inspector "Group Info" header updates title + avatar reactively.
3. Inspector "invite member" flyout shows enriched display names + avatars (parity with
   the create-group dialog fix in `2cb88a62`/`238349f5`).

## Root cause analysis

### Local mutations publish nothing the UI can hear

`GroupChannel.RenameGroup` / `SetAvatar` / `SetDescription` raise `IDomainEvent`s
(`GroupRenamedEvent`, `GroupAvatarChangedEvent`, `GroupDescriptionChangedEvent`), but
`GroupLifecycleService.DrainDomainEventsAsync` filters on `is IApplicationEvent` — they are
dropped. No other publish happens for local commits. `ProfileInspectorViewModel` ~L197
documents the gap in a comment: *"group profile mutations publish no dedicated application
event."*

Keeping `GroupChannel`'s `IDomainEvent`s pure inside `Percolator.Domain` and publishing an
`IApplicationEvent` from `GroupLifecycleService` **after relay commit + local persistence**
is the right Onion boundary — uncommitted domain events must not trigger UI reloads.

### Inbound changes are already half-wired

`GroupStateSynchronizer.ReconcileFromRelayAsync` publishes
`GroupRosterSynchronizedApplicationEvent` on every effective rebase (snapshot revision >
local epoch). Both `ConversationStateService` and `ProfileInspectorViewModel` already
subscribe → reload → remote title edits DO surface today. Avatar stays stale (next item).

### Group avatars live in the wrong owner

`ConversationStateService.FetchConversationsAsync` only populates `avatarByPeer` for
**direct** peers, so `SyncInPlace` writes `existing.AvatarBytes = null` for groups on every
reload. `ChatsSidebarViewModel.RefreshGroupAvatarsAsync` then fills them lazily — but its
`_groupAvatarFetches` dedup (`HashSet<Guid>`) **never clears**: once fetched, a channel's
avatar is never re-fetched within a session, and a failed fetch is marked fetched forever.

Worse — any sidebar-side dedup keyed on a version hash is defeated by the same wipe: every
reload nulls `AvatarBytes` before the sidebar sees it, and a hash-match skips the refetch,
leaving the avatar permanently blank until the next edit. **Group avatars must move into
`ConversationStateService` like direct avatars** — a ViewModel must not fetch blobs and
mutate a shared state service's models.

### Invite flyout shows raw nicknames/IDs

`PeerInviteCandidateModel(PeerId, DisplayName)` is populated from
`PeerContactSummaryReadModel.DisplayName` (nickname → raw GUID fallback) — same defect class
as the create-group dialog fixed previously.

---

## Implementation — 8 commits

### Commit 1: `GroupStateChangedApplicationEvent` + propagation

**New file** `Percolator.PluginSdk/Events/GroupStateChangedApplicationEvent.cs` — one honest
event for every committed local group mutation, carrying the ledger mutation kind:

```csharp
public sealed record GroupStateChangedApplicationEvent(
    ChannelId ChannelId,
    PublicIdentityId LocalOwnerId,
    EpochNumber Epoch,
    GroupLedgerMutationKind MutationKind,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
```

`GroupLedgerMutationKind` already exists in `Percolator.Domain.Delivery.Hosting`
(`ModifyTitle`=5, `ModifyTimer`=6, `ModifyRole`=7, `ModifyMemberProfile`=8,
`ModifyAvatar`=9, `ModifyDescription`=10, `AddPending`=1, `DeleteMember`=4) and already
crosses the layer boundary via `RelayMutationDelta`.

**Publish sites** in `GroupLifecycleService` — after `commitResult` success AND
`signedChange != null` (skips true no-ops):

| Method | Kind |
|---|---|
| `RenameGroupAsync` | `ModifyTitle` |
| `SetGroupDisappearingTimerAsync` | `ModifyTimer` |
| `SetGroupAvatarAsync` (set + clear) | `ModifyAvatar` |
| `SetGroupDescriptionAsync` | `ModifyDescription` |
| `ChangeMemberRoleAsync` | `ModifyRole` |
| `UpdateOwnMemberProfileAsync` | `ModifyMemberProfile` |
| `EvictGroupMemberAsync` | `DeleteMember` — **alongside** the existing `GroupMemberRemovedApplicationEvent` (subscribers rely on it for eviction semantics) |
| `InviteGroupMemberAsync` | `AddPending` — only when the ledger actually mutated (`CommitGroupMutationAsync` path, not the already-pending short-circuit) |

- **Inbound: no change.** `ReconcileFromRelayAsync` already publishes
  `GroupRosterSynchronizedApplicationEvent` on rebase; subscribers reload.

**Subscribers:**

- `ConversationStateService` — `ObserveEvent<GroupStateChangedApplicationEvent>` →
  `TriggerReload` when
  `evt.LocalOwnerId == activePersona || _conversationsList.Any(c => c.ConversationId == evt.ChannelId)`.
  Channel-membership covers shared-group vaults where another local persona committed the
  edit. Group title then refreshes for free (`conv.Title` reads `channel.Name`).
- `ProfileInspectorViewModel` — same event → `LoadGroupAsync(evt.ChannelId, ++_loadVersion)`
  when `Group?.ChannelId == evt.ChannelId`, marshaled onto the UI thread via
  `.ObserveOnCurrentSynchronizationContext()` before `.SubscribeAwait(..., AwaitOperation.Sequential)`
  (`[VM-017]`/`[R3-011]` — `Group?.ChannelId` and `++_loadVersion` must stay on-UI; matches
  the existing `GroupRosterSynchronizedApplicationEvent` handler at ~L200). `AddTo(ref Bag)`.
  Replace the stale comment at ~L197.

### Commit 2: group avatars move into `ConversationStateService` (canonical owner)

Direct avatars are already owned by `ConversationStateService` + `IPersonaAvatarCache`
(singleton, `Percolator.Desktop/Common/Services`) → `ConversationSummaryModel.AvatarBytes`
is shared by every VM. Groups get the identical pipeline:

- **New `IGroupAvatarCache` + `GroupAvatarCache`** in `Percolator.Desktop/Common/Services`
  (singleton, mirrors `IPersonaAvatarCache`). **It must resolve scoped services
  (`IGroupProfileQueryService`, `IGroupAvatarReferenceSerializer`, `IBlobStorageService`)
  through injected `IServiceScopeFactory` per call** — exactly like
  `PersonaAvatarCache.GetPeerAvatarCoreAsync` (`PersonaAvatarCache.cs:43-44`); injecting
  scoped services into the singleton ctor is the [VM-020] trap.
  ```csharp
  Task<byte[]?> GetAvatarAsync(ChannelId channelId, string? avatarHashHint = null, CancellationToken ct = default);
  ```
  Cache entry: `ConcurrentDictionary<Guid /* channelId */, (string? Hint, string RefHash, byte[] Bytes)>`.
  **The hint is a pure optimization, never an eviction signal** — `null` means "no
  fast-path hint", *not* "avatar cleared":

  1. `avatarHashHint != null` && `entry.Hint == hint` → return `entry.Bytes`
     (no profile query, no blob IO — the reload fast path).
  2. Otherwise resolve the channel's `GroupProfileReadModel`:
     - `Avatar is None` → evict entry + return `null` (the only eviction path —
       covers avatar removal).
     - `Avatar is Custom` → `refHash = SHA256(SerializedReference)`;
       `entry.RefHash == refHash` → return cached bytes (same ref, new hint —
       bytes still valid); else `DownloadBlobAsync` → store `(hint, refHash, bytes)`.

  This kills the null-delegation footgun: `DesktopInspectorActionService.
  GetGroupAvatarBytesAsync(channelId)` delegates with `hint: null` and still returns
  correct fresh bytes (it must — callers other than the read model have no hint).

  The fetch pipeline (profile → `IGroupAvatarReferenceSerializer` → `IBlobStorageService.
  DownloadBlobAsync`) moves **out of `DesktopInspectorActionService.GetGroupAvatarBytesAsync`**
  into `GroupAvatarCache`; the action service delegates to the cache so nothing
  duplicates.

- **Lifecycle ([UISS-007])**: `GroupAvatarCache : IDisposable`, registered singleton in
  `DesktopSessionServiceCollectionExtensions` alongside `PersonaAvatarCache` — vault
  lock / session teardown disposes it, so decrypted PNGs never linger across sessions.
  No explicit per-persona invalidation is needed: entries are keyed by globally-unique
  `ChannelId` and verified by ref-hash, so a stale entry can never serve wrong bytes.
- `ConversationSummaryReadModel` gains `string? AvatarHash` — populated **only for groups**
  as `Convert.ToHexString(SHA256(row.EncryptedAvatar))[..16]` in
  `SqlConversationListQueryService` (ciphertext flips on every avatar mutation; null when
  cleared). This is the **hint** value — deliberately computed from the encrypted column,
  not the decrypted reference, since the read model must not decrypt. The cache's internal
  `RefHash` (from `SerializedReference`) is the correctness gate; the hint only needs to be
  a stable, mutation-sensitive token.
- `ConversationStateService` injects `IGroupAvatarCache`; `FetchConversationsAsync` resolves
  group avatars **off the UI thread** (`GetAvatarAsync(conv.ChannelId, conv.AvatarHash, ct)`)
  and seeds `avatarByPeer` with the existing synthetic key
  `new PublicIdentityId(conv.ChannelId.Value)` — the desired-list builder's
  `avatarByPeer.GetValueOrDefault(peerId)` then yields real bytes for groups, and
  `SyncInPlace` can no longer wipe them. `ConversationSummaryModel` gains a settable
  `string? AvatarHash`: the desired build assigns `conv.AvatarHash`, and **`SyncInPlace`
  must copy `wanted.AvatarHash → existing.AvatarHash`** alongside the other fields it
  already syncs.
- **Delete `ChatsSidebarViewModel.RefreshGroupAvatarsAsync` + `_groupAvatarFetches`
  entirely** — keep the `_inspectorActions` dependency (Commit 5's Clear History /
  Leave Group commands use it).
- Bonus: `ProfileInspectorViewModel` may fast-path `conversation?.AvatarBytes` /
  `conversation?.AvatarHash` in `LoadGroupAsync` before delegating to the action service —
  and `ChatViewModel`'s header pill can read `ConversationSummaryModel.AvatarBytes`
  directly (optional cleanup, not required).

### Commit 3: invite candidate enrichment + filtering

- `PeerInviteCandidateModel` → `(PeerId, DisplayName, byte[]? AvatarBytes)` in
  `InspectorModels.cs`.
- `LoadInviteCandidatesAsync` — enrich from `_conversations.Conversations` (already
  injected) using the `GroupBy`-dedup + avatar-preference map from
  `GroupCreationDialogViewModel.RefreshContactsForSelectedRelay`; fallback
  `contact.DisplayName`.
- **Filter `c.State == ContactState.Active`** — matching
  `GroupCreationDialogViewModel` (`GroupCreationDialogViewModel.cs:131`). Today blocked/
  pending contacts appear in the flyout and fail on click.
- Flyout `ItemTemplate` — `PeerAvatar` 28px + `TextBlock` inside the invite `Button`,
  mirroring `GroupCreationDialog.axaml`.
- **Empty state**: when `InviteCandidates` is empty the flyout currently renders a blank
  ListBox — expose `[ObservableProperty] bool _showInviteEmptyState` set after building the
  collection (explicit + unit-testable rather than relying on `Count` change notification),
  and a `TextBlock` ("No contacts available to invite", secondary brush) alongside the
  ListBox bound to it.

### Commit 4: inspector roster correctness (sweep findings)

Fixes from the group/inspector sweep — all verified in this worktree:

- **Broken promote/demote XAML** (`ProfileInspectorView.axaml:304,313`): `Content="↑"` and
  `Content="↓"` sit *inside* the `<Button>...</Button>` body, so the buttons render the
  literal text `Content="↑"`. Move to attributes (`<Button ... Content="↑" />`), matching
  the `✕` evict button at L318 which is already correct.
- **Self-inspection** (`ProfileInspectorViewModel.OpenMemberInspector` ~L658): navigating
  to `DirectPeer` with `member.MemberId == persona.IdentityId` opens `Contact Info` for
  your own identity (Block Contact / Delete Contact / no safety number). Guard:
  `if (member.MemberId == persona.IdentityId) return;` — own row stays clickable but
  inert, consistent with `CanEvict` already excluding self.
- **Invited vs active members look identical**: `GroupMemberItemModel` already carries
  `State` (`MembershipState.Active`/`Invited`) but the row renders only `DisplayName` +
  `Role`. Add an "Invited" badge `TextBlock` (`IsVisible="{Binding State, Converter=...}"`
  or a precomputed `IsInvited` bool on the model — prefer the bool to avoid a new
  converter) shown when `State is MembershipState.Invited`; pending members also read
  correctly under role/demote logic since `canPromote`/`canDemote` already require
  `isActive`.
- **Group `Clear History` parity** (optional, low-risk): `ClearChannelHistoryAsync` on
  `_actions` is already channel-scoped and used by `DirectPeer` (`ClearHistoryAsync` L575:
  confirm dialog → `_actions.ClearChannelHistoryAsync(persona.IdentityId, ChannelId, ct)`,
  no admin check — any member clears only their local view). Add a `ClearGroupHistory`
  command mirroring it (guard `Group is null`, confirm text mentioning `Group.Title`,
  call with `Group.ChannelId`) + a `Clear History` button in `Group Info` above
  `Leave Group`.

`LoadDownscaledPngBytes` (`Avalonia.Media.Imaging.Bitmap` inside the VM) is extracted
into `IImageDownscalerService` in Commit 6 — not deferred after all.

### Commit 5: conversation-row context menus

Symmetrical `MenuFlyout`s on both row types. Direct rows already have a flyout
(`ChatsSidebarView.axaml:100-106`, "Delete Contact" only) — extend it; group rows have
none — add the same `Grid.ContextFlyout`.

- **Direct row:** Contact Info · Mute/Unmute · Clear History · ─ · Delete Contact
- **Group row:** Group Info · Mute/Unmute · Clear History · ─ · Leave Group

New sidebar commands on `ChatsSidebarViewModel`:

- **Pending-outbound guard**: `IsPendingOutbound` direct rows have `ConversationId ==
  null` — every command that touches the channel
  (`OpenConversationInspector`, `ToggleConversationMute`, `ClearConversationHistory`)
  must guard `row.ConversationId is { } channelId` rather than calling `.Value`
  (unconditional `.Value` throws `InvalidOperationException` on right-click). For clean
  UX also hide the channel-dependent items on pending rows
  (`IsVisible="{Binding !IsPendingOutbound}"`); `Contact Info` may remain since the
  inspector target is peer-keyed, but the command still no-ops without a channel.
- `OpenConversationInspectorCommand(row)` — **select-then-open ordering is load-bearing**:
  `ProfileInspectorViewModel` closes the panel whenever `SelectedConversationId` changes
  (`ProfileInspectorViewModel.cs:144-152`). Right-clicking an *unselected* row must
  `_navigationService.SelectConversation(row.ConversationId.Value)` **first** (the
  close-subscriber fires while `IsInspectorOpen` is still false → no-op), then
  `_navigationService.OpenInspector(target)`. Reversed order opens-then-instantly-closes.
  Targets: direct → `new InspectorTarget(DirectPeer, row.PeerOrGroupId)`; group →
  `new InspectorTarget(Group, new PublicIdentityId(channelId.Value))` where `channelId`
  is the guarded `ChannelId` (`row.ConversationId` is `ChannelId?`; synthetic key
  pattern, same as inspector tests).
- `ToggleConversationMuteCommand(row)` — `IsMuted ? SetMuteAsync(Off) : SetMuteAsync(Always)`
  via `IConversationMuteStateService`. Rendered as two `MenuItem`s —
  "Mute Notifications" `IsVisible="{Binding !IsMuted}"`, "Unmute Notifications"
  `IsVisible="{Binding IsMuted}"` — no converter needed.
- `ClearConversationHistoryCommand(row)` — confirm dialog (same copy pattern as the
  inspector's `ClearHistoryAsync`) → `_inspectorActions.ClearChannelHistoryAsync(
  persona.IdentityId, row.ConversationId.Value, ct)` — works for both kinds, no admin
  check (clears the local view only).
- `LeaveGroupCommand(row)` — confirm dialog →
  `_inspectorActions.EvictGroupMemberAsync(channelId, persona.IdentityId,
  persona.IdentityId, ct)` — self-evict, mirroring `LeaveGroupAsync` at
  `ProfileInspectorViewModel.cs:816`.

**Mute reactivity ([UISS-011] enrichment):**

- `ConversationSummaryModel` gains `bool IsMuted` — enriched in
  `ConversationStateService.FetchConversationsAsync` via
  `IConversationMuteStateService.IsMutedAsync` (same canonical pass as avatars);
  `SyncInPlace` copies the field.
- `IConversationMuteStateService` gains a Desktop-internal
  `Observable<ConversationMuteChanged>` — `ConversationMuteChanged` is a new
  `record (PublicIdentityId OwnerId, ChannelId ChannelId, ConversationMuteState State)`
  in `Percolator.Desktop/Common/Services`, raised inside `SetMuteAsync` via a private
  `Subject<>` — both the
  inspector combo and the sidebar toggle funnel through it, so no caller-side patching.
  `ConversationStateService` subscribes and flips `IsMuted` in place on the matching
  model — **marshaled via `OnUiThread.Post`/`OnUiThread.RunAsync` under `_lock` per
  [UISS-002]** (the observable fires off the `SetMuteAsync` call path, which isn't
  UI-affine) — so menu labels stay true regardless of which surface toggled.

### Commit 6: thread-safety + session-leak sweep

Mechanical fixes from the spec-deviation sweep — all verified in this worktree:

- **Unmarshaled subscriptions ([VM-017]/[R3-011])** — add
  `.ObserveOnCurrentSynchronizationContext()` to:
  - `ChatViewModel.cs:330,339,350,361` (`PeerIdentityKeyChangedEvent`,
    `PeerVerificationChangedEvent`, `ChannelDisappearingTimerChangedEvent`,
    `ChannelMessagesReadEvent`)
  - `ChatComposerViewModel.cs:193,202` (`PeerIdentityKeyChangedEvent`,
    `PeerVerificationChangedEvent`)
  - `ProfileInspectorViewModel.cs:139,144,155,164` (`ActiveInspectorTarget`,
    `SelectedConversationId`, `PeerIdentityKeyChangedEvent`,
    `PeerVerificationChangedEvent`) — navigation observables marshal too, for
    consistency with the R3-011 rule (L175/L199 already comply).
- **`IImageDownscalerService`** in `Common/Services` — one shared
  `Task<byte[]?> DownscaleToPngAsync(string path, CancellationToken)` implementing the
  ≤256px / ≤512 KiB contract (port the existing `LoadDownscaledPngBytes` body verbatim);
  stateless → registered singleton on the **root** container (not the session
  collection), injected into the four call sites `GroupCreationDialogViewModel`,
  `ProfileInspectorViewModel`, `PersonaProfileDrawerViewModel`,
  `CreatePersonaDialogViewModel` (delete the private methods). Fixes the [VM-002]
  `Avalonia.Media.Imaging.Bitmap`-in-VM violation and the drift risk.
- **Group leave/eviction session leaks ([UISS-007])** — `SessionScopeFactory` and
  `ChatDraftStateService` subscribe to `PeerContactDeletedEvent` +
  `PersonaRelayUnlinkedEvent` but not `GroupMemberRemovedApplicationEvent` (carries
  `ChannelId` + `MemberId`), so leaving a group leaks the cached `ChatViewModel` (with
  its 1-second `Observable.Interval`) and the volatile draft:
  - `SessionScopeFactory`: `if (evt.MemberId == CurrentPersona?.IdentityId)
    EvictChat(evt.ChannelId)` — **must be persona-gated**: evicting on *any* member
    removal would tear down our live session while we're still in the channel.
  - `ChatDraftStateService`: `ClearDraft(evt.MemberId, evt.ChannelId)` unconditionally —
    drafts are keyed `(persona, channel)`, so a non-local `MemberId` is a harmless
    no-op; no gate needed.
  - Covers both surfaces automatically: Commit 5's sidebar Leave and the inspector's
    `LeaveGroupAsync` both publish the event.
- **Excise `ChatDraftModel.ExpireAfterSeconds`** — dead since the fake composer timer
  was removed: drop the positional param, fix `ChatComposerViewModel.cs:857`
  (`ExpireAfterSeconds: null`), simplify the `SaveDraft` empty-check
  (`ChatDraftStateService.cs:95`), update `ChatDraftStateServiceTests.cs:57,70` (the
  300-retained test goes away with the field).

### Commit 7: conversation-list SQL aggregation (perf)

`SqlConversationListQueryService.GetConversationsAsync` (L93-97) materializes **every
unexpired `ChatMessageEntity` across all channels** on every reload — every send,
receive, and mark-read — just to compute `latestByChannel` + `unreadCountByChannel`
in memory. O(all messages) CPU/GC per UI refresh.

- Unread counts → SQL `GROUP BY ChannelId` `SELECT ChannelId, COUNT(*)`.
- Latest-per-channel → **use a per-channel correlated query, not a window function**:
  for each `channelId` in the user's channel list,
  `db.ChatMessages.AsNoTracking().Where(m => m.ChannelId == channelId && unexpired)
   .OrderByDescending(m => m.ReceivedAtUnixMs ?? m.TimestampUnixMs)
   .ThenByDescending(m => m.Id).FirstOrDefaultAsync(ct)` — O(channels) indexed seeks,
  guaranteed EF translation, zero ordering-semantics risk. (A `ROW_NUMBER()` window
  function is a valid optimization but only if EF/SQLite translates it — don't try it
  first.)
- **Acceptance criterion: no full-entity materialization; rows returned are
  O(channels + latest-only)**, identical ordering semantics.

### Commit 8: bounded LRU for binary asset caches (`PersonaAvatarCache` + `GroupAvatarCache`)

Both `PersonaAvatarCache` and `GroupAvatarCache` hold decrypted PNGs (up to 512 KiB each)
in unbounded `ConcurrentDictionary`s. Because both are lossless read-through caches over
local storage, bounding them with an LRU prevents unbounded RAM growth in long sessions
without ever losing data:

- **New `BoundedLruCache<TKey, TValue>`** in `Percolator.Desktop/Common/Collections` —
  thread-safe (`lock`), O(1) `TryGet` (promotes to MRU), `Set` (evicts LRU past capacity),
  `Remove`, `Clear`.
- **Generous capacity:** `MaxEntries = 256` (easily covers active rosters and sidebars
  without thrashing, while capping worst-case memory even at 512 KiB/image).
- **Adopt in both binary caches:**
  - `PersonaAvatarCache`: replace unbounded `ConcurrentDictionary` with
    `BoundedLruCache<(PublicIdentityId Owner, PublicIdentityId Peer), (uint Revision, byte[] Png)>(256)`.
  - `GroupAvatarCache`: replace unbounded `ConcurrentDictionary` with
    `BoundedLruCache<Guid, (string? Hint, string RefHash, byte[] Bytes)>(256)`.
- Canonical SQLite projections (`ConversationStateService`, `RelayStateService`,
  `InboundRequestStateService`) intentionally stay **non-LRU** so persisted items are
  never silently hidden from the UI.

---

## Test plan

| Layer | Coverage |
|---|---|
| `GroupLifecycleServiceTests` | every committed mutation publishes `GroupStateChangedApplicationEvent` with the right `MutationKind` (`RecordingEventPublisher`); no-op rename publishes nothing; evict still publishes `GroupMemberRemovedApplicationEvent`; already-pending invite skips publish |
| `GroupAvatarCache` tests | matching hint → hit, zero profile/blob IO; differing hint + same ref → cached bytes (no re-download); differing hint + new ref → re-download; `Avatar is None` → evict + null; `hint: null` delegation still resolves correctly (no footgun) |
| `ConversationStateService` tests | event → reload; group rows carry `AvatarBytes` + `AvatarHash` post-reload |
| `SqlConversationListQueryServiceTests` | `AvatarHash` populated for groups, null for directs, changes across avatar mutations |
| Inspector VM tests | event → `LoadGroupAsync` reload; invite candidates carry enriched name + avatar bytes; blocked/pending contacts filtered out; `ShowInviteEmptyState` toggles; `OpenMemberInspector` no-ops on own identity; `IsInvited` true for `MembershipState.Invited` rows |
| `ChatsSidebarViewModel` tests | `OpenConversationInspector` selects before opening (assert `SelectConversation` observed before `OpenInspector` on the nav double); mute toggle writes `Always`/`Off`; `ClearConversationHistory` + `LeaveGroup` confirm-dialog paths; mute-changed observable flips `IsMuted` on the live model |
| `ConversationMuteStateService` tests | `SetMuteAsync` raises `ConversationMuteChanged` on the observable |
| `SessionScopeFactoryTests` | `GroupMemberRemovedApplicationEvent` evicts the channel scope when `MemberId` is the current persona; does **not** evict when another member is removed |
| `ChatDraftStateServiceTests` | `GroupMemberRemovedApplicationEvent` clears `(member, channel)` drafts; `ExpireAfterSeconds`-free model round-trips |
| `IImageDownscalerService` tests | ≤256px bound, ≤512 KiB cap, non-image → null (port the mirrored VM behavior) |
| `SqlConversationListQueryServiceTests` | same observable results with aggregation pushed to SQL (existing tests are the regression net); ordering tie-break preserved |
| `BoundedLruCacheTests` | promotes on `TryGet`, evicts least-recently-used past capacity, `Remove`/`Clear` behave cleanly under concurrent access |

## Edge cases

- Rename to identical title → `signedChange == null` → no publish (no phantom reload).
- Avatar clear → `ModifyAvatar` publishes → read-model hash goes null → `GetAvatarAsync`
  resolves profile → `Avatar is None` → evict + null → `SyncInPlace` writes
  `AvatarBytes = null` — row goes identicon, correct.
- Inbound avatar change → rebase → roster-synced event → reload → new hash → cache miss →
  refetch — reactive end to end.
- Shared group across two local personas → channel-membership check still reloads.
- Blob fetch failure → hash not recorded → retries on next reload only.
- Right-click "Contact Info" on an unselected row → select-first ordering prevents the
  selection-changed close-subscriber from tearing down the panel that just opened.
- Inspector-initiated mute → `ConversationMuteChanged` → sidebar `IsMuted` flips without
  a full reload (and vice versa).
- Another member evicted while we remain in the group → `SessionScopeFactory`
  persona-gate leaves our cached `ChatViewModel` + drafts intact.
- Local persona leaves/evicted → event-driven scope+draft teardown even when the leave
  was initiated outside the UI (e.g. a second client).

## Working assumptions

- **No users in production** — the app has no deployed user base, so no database
  migrations or backwards-compatibility shims are required. Schema/read-model changes
  (e.g. `ConversationSummaryReadModel.AvatarHash`, Commit 7's query rewrite) can alter
  shapes freely; existing dev vaults may be discarded.
- **Parallelization is welcome** — independent commits can run on separate worktrees
  and/or via subagents. Natural parallel lanes: Commit 7 (Infrastructure-only) is
  disjoint from all Desktop work; Commits 3+4 (inspector) are largely disjoint from
  Commits 1+2 (event + avatar pipeline) except the inspector's new event subscription.
  Commit 5 touches `ChatsSidebarViewModel`/`.axaml` — disjoint from the inspector
  commits but shares `ConversationStateService` with Commit 2, so land 2 before 5 or
  expect a small rebase.

## Deliberately out of scope

- Relay-scoping invite candidates to the group's relay (orthogonal consent question).
- Inspector `ChatViewModel` header switching to canonical `AvatarBytes` (optional bonus).
- `IPeerVerificationStateService` — the three VMs (`ChatViewModel`,
  `ChatComposerViewModel`, `ProfileInspectorViewModel`) each subscribe to
  `PeerIdentityKeyChangedEvent`/`PeerVerificationChangedEvent` and each run their own
  `GetPeerVerificationAsync` for the same peer. Worth consolidating (or projecting
  `NeedsApproval` onto `ConversationSummaryModel`), but it needs its own
  event-ownership design — separate slice.

## Open question

None remaining — `ChangeMemberRoleAsync`/`UpdateOwnMemberProfileAsync` are included via the
unified `GroupStateChangedApplicationEvent` (roster mutations ride the same event with
honest `MutationKind`s rather than overloading a "profile" event).
