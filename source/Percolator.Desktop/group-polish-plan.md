# Group Polish Plan — Reactive Group Profile Surfaces

Branch: `polish/group-ux` (worktree `group-polish`, forked from `main` @ `238349f5`)

## Goal

Make group surfaces reactive to profile changes the same way direct chats are:

1. Sidebar group list updates title + avatar on local *and* inbound group profile edits.
2. Inspector "Group Info" header updates title + avatar reactively.
3. Inspector "invite member" flyout shows enriched display names + avatars (parity with the create-group dialog fix in `2cb88a62`/`238349f5`).

## Root cause analysis

### Local mutations publish nothing the UI can hear

`GroupChannel.RenameGroup` / `SetAvatar` / `SetDescription` raise `IDomainEvent`s
(`GroupRenamedEvent`, `GroupAvatarChangedEvent`, `GroupDescriptionChangedEvent`), but
`GroupLifecycleService.DrainDomainEventsAsync` filters on `is IApplicationEvent` — they are
dropped. No other publish happens for local commits. The inspector's own comment admits it
(`ProfileInspectorViewModel.cs` ~L197): *"group profile mutations publish no dedicated
application event."*

### Inbound changes are already half-wired

`GroupStateSynchronizer.ReconcileFromRelayAsync` publishes
`GroupRosterSynchronizedApplicationEvent` on every effective rebase (snapshot revision > local
epoch). Both `ConversationStateService` and `ProfileInspectorViewModel` already subscribe →
reload → remote title edits DO surface today. Avatar stays stale (see below).

### Group avatars have a second, independent defect

`ChatsSidebarViewModel.RefreshGroupAvatarsAsync` dedups via `_groupAvatarFetches`
(`HashSet<Guid>` of channel ids). Once fetched, a channel's avatar is **never** re-fetched —
not on reload, not ever within a session. So even where a reload DOES happen (inbound),
`AvatarBytes` stays stale. Also: a failed fetch is marked fetched forever → never retries.

### Invite flyout shows raw nicknames/IDs

`PeerInviteCandidateModel(PeerId, DisplayName)` is populated from
`PeerContactSummaryReadModel.DisplayName` (nickname → raw GUID fallback), same defect class as
the create-group dialog fixed previously.

---

## Implementation — 3 commits

### Commit 1: `GroupProfileChangedApplicationEvent` + propagation (name reactivity)

**New file** `Percolator.PluginSdk/Events/GroupProfileChangedApplicationEvent.cs` — mirrors
`GroupRosterSynchronizedApplicationEvent` exactly:

```csharp
public sealed record GroupProfileChangedApplicationEvent(
    ChannelId ChannelId,
    PublicIdentityId LocalOwnerId,
    EpochNumber Epoch,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
```

**Publish sites** in `GroupLifecycleService` — after `commitResult` success AND
`signedChange != null` (skips true no-ops):

- `RenameGroupAsync` (~L744)
- `SetGroupAvatarAsync` — covers both set AND clear (null avatar still commits when different)
- `SetGroupDescriptionAsync`
- `ChangeMemberRoleAsync` + `UpdateOwnMemberProfileAsync` — same gap, member rows need it for
  role badges / profile cards; same one-line fix
- **Inbound: no change.** `ReconcileFromRelayAsync` already publishes
  `GroupRosterSynchronizedApplicationEvent` on rebase; subscribers reload. Keeps event
  semantics honest (roster-synced = inbound signal).

**Subscribers:**

- `ConversationStateService` — `ObserveEvent<GroupProfileChangedApplicationEvent>` →
  `TriggerReload` when
  `evt.LocalOwnerId == activePersona || _conversationsList.Any(c => c.ConversationId == evt.ChannelId)`.
  (Channel-membership check also covers shared-group vaults where a *different* local persona
  committed the edit — same pattern as the `GroupMemberRemovedApplicationEvent` handler.)
  Group title then refreshes for free: reload re-queries `ConversationSummaryReadModel.Title`
  which reads `channel.Name`.
- `ProfileInspectorViewModel` — same event → `LoadGroupAsync(evt.ChannelId, ++_loadVersion)`
  when `Group?.ChannelId == evt.ChannelId` (`SubscribeAwait`, `AwaitOperation.Sequential`,
  `AddTo(ref Bag)` — mirrors the roster-synced handler). Update the stale comment at ~L197.

### Commit 2: group avatar freshness (sidebar pic reactivity)

- `ConversationSummaryReadModel` gains `string? AvatarHash` — populated **only for groups**
  as `Convert.ToHexString(SHA256(row.EncryptedAvatar))[..16]` in
  `SqlConversationListQueryService`. The ciphertext flips on every avatar mutation → natural
  version marker; null when the avatar is cleared. Directs keep null (peer avatar semantics
  unchanged).
- `ConversationSummaryModel` — populate `AvatarHash` for groups in the desired-list build in
  `ConversationStateService` (`SyncInPlace` already copies the field at ~L444).
- `ChatsSidebarViewModel.RefreshGroupAvatarsAsync` — `_groupAvatarFetches` becomes
  `Dictionary<Guid, string>` (channel → last-fetched hash):
  - `group.AvatarHash == null` → `group.AvatarBytes = null` (avatar removal surfaces) and drop
    marker
  - marker hash == current && `AvatarBytes` present → skip
  - hash differs / no marker → fetch via `GetGroupAvatarBytesAsync`, set bytes, record hash;
    fetch failure leaves marker unset → retries on next refresh (fixes fail-once-forever too)

### Commit 3: invite candidate enrichment

- `PeerInviteCandidateModel` → `(PublicIdentityId PeerId, string DisplayName, byte[]? AvatarBytes)`
  in `InspectorModels.cs`.
- `ProfileInspectorViewModel.LoadInviteCandidatesAsync` — enrich from
  `_conversations.Conversations` (already injected) using the same `GroupBy`-dedup +
  avatar-preference map as `GroupCreationDialogViewModel.RefreshContactsForSelectedRelay`;
  fallback `contact.DisplayName`.
- Flyout `ItemTemplate` (`ProfileInspectorView` group section) — `PeerAvatar` 28px +
  `TextBlock` inside the invite `Button`, mirroring `GroupCreationDialog.axaml`.

---

## Test plan

| Layer | Coverage |
|---|---|
| `GroupLifecycleServiceTests` | rename/avatar/description commits publish `GroupProfileChangedApplicationEvent` via `RecordingEventPublisher.PublishedEvents`; no-op rename publishes nothing; role/member-profile commits publish too |
| `ConversationStateService` tests | event → reload (mirror the existing roster-synced test) |
| `SqlConversationListQueryServiceTests` | `AvatarHash` populated for groups, null for directs, changes across avatar mutations |
| `ChatsSidebarViewModel` tests | hash change → refetch; hash null → bytes cleared; failure → retried on next refresh |
| Inspector VM tests | event → `LoadGroupAsync` reload; invite candidates carry enriched name + avatar bytes |

## Edge cases handled

- Rename to identical title → `signedChange == null` → no publish (no phantom reload).
- Avatar clear → commit → publish → `AvatarHash` goes null → sidebar clears `AvatarBytes`.
- Inbound avatar change → rebase → roster-synced event → reload → new hash → refetch.
- Shared group across two local personas → channel-membership check in
  `ConversationStateService` still reloads.
- Failed avatar fetch → marker unset → retry on next reload, but only once per reload pass.

## Deliberately out of scope

- Relay-scoping invite candidates to the group's relay (creation dialog scopes by selected
  relay; the invite flyout currently lists all non-member contacts — orthogonal consent
  question).
- Per-member profile-card updates in the inspector member list riding peer-profile events
  (already covered by `PeerProfileUpdatedApplicationEvent` reloads).

## Open question

Publish `GroupProfileChangedApplicationEvent` from `ChangeMemberRoleAsync` /
`UpdateOwnMemberProfileAsync` too (member-row freshness, same one-line fix) — included above
by default; flag if you want this slice strictly title/avatar/description.
