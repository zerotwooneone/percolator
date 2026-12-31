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

## Implementation — 3 commits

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
  when `Group?.ChannelId == evt.ChannelId` (`SubscribeAwait`, `AwaitOperation.Sequential`,
  `AddTo(ref Bag)`). Replace the stale comment at ~L197.

### Commit 2: group avatars move into `ConversationStateService` (canonical owner)

Direct avatars are already owned by `ConversationStateService` + `IPersonaAvatarCache`
(singleton, `Percolator.Desktop/Common/Services`) → `ConversationSummaryModel.AvatarBytes`
is shared by every VM. Groups get the identical pipeline:

- **New `IGroupAvatarCache` + `GroupAvatarCache`** in `Percolator.Desktop/Common/Services`
  (singleton, mirrors `IPersonaAvatarCache`):
  ```csharp
  Task<byte[]?> GetAvatarAsync(ChannelId channelId, string? avatarHash, CancellationToken ct = default);
  ```
  Hash-keyed `ConcurrentDictionary<Guid, (string Hash, byte[] Bytes)>`:
  `avatarHash == null` → evict + return null (avatar cleared); cached hash matches → cached
  bytes; otherwise fetch → store under the new hash.
  The fetch pipeline (profile → `IGroupAvatarReferenceSerializer` → `IBlobStorageService.
  DownloadBlobAsync`) moves **out of `DesktopInspectorActionService.GetGroupAvatarBytesAsync`**
  into `GroupAvatarCache`; the inspector action service delegates to the cache so nothing
  duplicates.
- `ConversationSummaryReadModel` gains `string? AvatarHash` — populated **only for groups**
  as `Convert.ToHexString(SHA256(row.EncryptedAvatar))[..16]` in
  `SqlConversationListQueryService` (ciphertext flips on every avatar mutation; null when
  cleared). Directs stay null — peer-avatar path untouched.
- `ConversationStateService` injects `IGroupAvatarCache`; `FetchConversationsAsync` resolves
  group avatars **off the UI thread** and seeds `avatarByPeer` with the existing synthetic
  key `new PublicIdentityId(conv.ChannelId.Value)` — the desired-list builder's
  `avatarByPeer.GetValueOrDefault(peerId)` then yields real bytes for groups, and
  `SyncInPlace` can no longer wipe them. Desired build also passes
  `avatarHash: conv.AvatarHash` into `ConversationSummaryModel`.
- **Delete `ChatsSidebarViewModel.RefreshGroupAvatarsAsync` + `_groupAvatarFetches`
  entirely**; drop the `_inspectorActions` dependency if nothing else uses it.
- Bonus: `ChatViewModel` header pill and `ProfileInspectorViewModel` can read
  `ConversationSummaryModel.AvatarBytes` directly — cuts redundant blob fetches (optional
  cleanup, not required).

### Commit 3: invite candidate enrichment (unchanged)

- `PeerInviteCandidateModel` → `(PeerId, DisplayName, byte[]? AvatarBytes)` in
  `InspectorModels.cs`.
- `LoadInviteCandidatesAsync` — enrich from `_conversations.Conversations` (already
  injected) using the `GroupBy`-dedup + avatar-preference map from
  `GroupCreationDialogViewModel.RefreshContactsForSelectedRelay`; fallback
  `contact.DisplayName`.
- Flyout `ItemTemplate` — `PeerAvatar` 28px + `TextBlock` inside the invite `Button`,
  mirroring `GroupCreationDialog.axaml`.

---

## Test plan

| Layer | Coverage |
|---|---|
| `GroupLifecycleServiceTests` | every committed mutation publishes `GroupStateChangedApplicationEvent` with the right `MutationKind` (`RecordingEventPublisher`); no-op rename publishes nothing; evict still publishes `GroupMemberRemovedApplicationEvent`; already-pending invite skips publish |
| `GroupAvatarCache` tests | hash match → cache hit (no repo/blob calls); hash change → refetch; null hash → evict + null |
| `ConversationStateService` tests | event → reload; group rows carry `AvatarBytes` + `AvatarHash` post-reload |
| `SqlConversationListQueryServiceTests` | `AvatarHash` populated for groups, null for directs, changes across avatar mutations |
| Inspector VM tests | event → `LoadGroupAsync` reload; invite candidates carry enriched name + avatar bytes |

## Edge cases

- Rename to identical title → `signedChange == null` → no publish (no phantom reload).
- Avatar clear → `ModifyAvatar` publishes → read-model hash goes null → cache evicts →
  `SyncInPlace` writes `AvatarBytes = null` — row goes identicon, correct.
- Inbound avatar change → rebase → roster-synced event → reload → new hash → cache miss →
  refetch — reactive end to end.
- Shared group across two local personas → channel-membership check still reloads.
- Blob fetch failure → hash not recorded → retries on next reload only.

## Deliberately out of scope

- Relay-scoping invite candidates to the group's relay (orthogonal consent question).
- Inspector `ChatViewModel` header switching to canonical `AvatarBytes` (optional bonus).

## Open question

None remaining — `ChangeMemberRoleAsync`/`UpdateOwnMemberProfileAsync` are included via the
unified `GroupStateChangedApplicationEvent` (roster mutations ride the same event with
honest `MutationKind`s rather than overloading a "profile" event).
