# Retrospective code review — `ui-improvement` (`0fcec220..HEAD`)

A 4-slice net-diff scan (57 files, +1679/−1231, 9 commits) of the UI-1..UI-8
implementation produced 15 candidates; fresh-context adversarial verification
confirmed **12** (1 regression-high, 2 high, 3 medium, 4 spec-gap/low, plus a
5-item test-gap batch) and rejected 3.

**Headline finding:** UI-3's switch from volatile staged rows to in-place
`IsPendingOutbound` flips silently broke the composer — `ChatComposerViewModel`
only refreshes on `Conversations.ObserveChanged()`, which in-place
`SyncInPlace` mutations never emit (the exact staleness class UI-6 fixed in
`ChatViewModel`; the composer was missed). The second cluster is shell nav:
removing both hamburgers left every non-click relay-activation path (quick
switcher, pending-requests panel, auto-select-after-add) unable to open the
conversation list — `shell-flow.md` already specs "selecting a different Relay
always selects and expands." A pre-existing cancellation bug also surfaced:
`ConnectAsync` has always received `CancellationToken.None`, so the dialog's
30 s budget never bounds the handshake.

## Implementation plan

Tiers: **T1** = confirmed user-visible bugs, **T2** = medium/correctness
edges, **T3** = spec-gaps + hygiene, **T4** = test coverage. One item is a
**human decision** (marked `⛔ DECIDE`); all others are mechanical.

### Batch 1 — live-update & navigation regressions (T1)

- **IMP-1 [high]** `Percolator.Desktop/Features/Chats/ViewModels/ChatComposerViewModel.cs:187-190`
  — composer blind to in-place pending→connected flips (correctness).
  `ConversationStateService.cs:162-192` mutates `match.IsPendingOutbound = false`
  in place on `DirectChannelActivatedEvent`; the reload's `SyncInPlace`
  (`:509-524`) copies via `updateExisting` — pure property mutation, no
  collection delta, no Move (sort key `(IsPinned, LastActivityUtc)` unchanged).
  `ObserveChanged` never fires → `Gate` stays `PendingAcceptance` → composer
  stays disabled until an unrelated add/remove/move.
  Fix: subscribe to the matched model's `PropertyChanged` for
  `IsPendingOutbound`/`DeliveryStatus`, mirroring `ChatViewModel`'s
  `ObserveMetadataSource` (`ChatViewModel.cs:905-927`).
  Verify: new test — seed pending model, flip `IsPendingOutbound`/`DeliveryStatus`
  in place, assert `CanSendMessage` re-enables without emitting
  `ObserveChanged`.

- **IMP-2 [high]** `Percolator.Desktop/Common/Navigation/ShellNavigationStateService.cs:104-108`
  — non-click relay activation never expands the chats sidebar (spec-gap vs
  `shell-flow.md:35` "selecting a different Relay always selects and expands").
  Callers that leave `IsChatsSidebarOpen=false`: `MainWindowViewModel.cs:223`
  (quick-switcher relay), `:231` (quick-switcher chat — partially masked),
  `PendingRequestsPanelViewModel.cs:329,383`, `RelayStateService.cs:315`
  (auto-select after add). No hamburgers remain; recovery is Ctrl+B or
  re-clicking the already-selected tile — undiscoverable.
  Fix: `NavigateToRelay` (and `NavigateLeftRail` where target is a relay)
  calls `SetChatsSidebarOpen(true)` in the service — same single-owner pattern
  as `ToggleChatsSidebar`.
  Verify: test — `NavigateToRelay` while closed asserts `IsChatsSidebarOpen`
  becomes true; `SelectRelay` same-relay branch still toggles (no regression
  to `TransportsSidebarViewModelTests.cs:182-206`).

- **IMP-3 [high, pre-existing]** `Percolator.Desktop/Features/Transports/ViewModels/AddConnectionDialogViewModel.cs:269-273`
  — `OffUiThread.RunAsync(t => _outboundWorkflow.ConnectAsync(..., t))` drops
  the second arg, so `ct = CancellationToken.None` (`OffUiThread.cs:21-22`).
  The 30 s `cts` (:223) covers the directory listing and link workflow but
  never reaches `ConnectAsync`; `probeTimeout` (3 s) bounds only the prekey
  fetch — `InitiateHandshakeAsync` gets `None` and can hang past the dialog
  budget with `IsProbing` stuck. Identical call site exists at base; surfaced,
  not introduced.
  Fix: `OffUiThread.RunAsync(t => ..., cts.Token)` (same pattern as the
  `LoadRelaysForPersonaAsync` call directly above).
  Verify: cancel the CTS mid-handshake (or assert forwarding via a fake) —
  `ConnectAsync` observes cancellation.

### Batch 2 — workflow persistence edges (T2)

- **IMP-4 [medium]** `Percolator.Application/Connections/OutboundConnectionWorkflow.cs:148-152`
  — `catch (Exception ex) when (ex is not OperationCanceledException)` is
  pre-existing, but the diff amplified it: it now calls
  `PersistPendingOfflineAsync`, persisting a `PeerContact` +
  `PendingAcceptance` channel + domain events for *any* thrown exception
  (contract/argument/provider bugs included), mislabelled "network exception"
  in the log. The provider contract is `DomainResult<PreKeyBundle>` — thrown
  exceptions reaching this clause are genuine faults, not declared failures.
  Fix: narrow the filter to transient transport exception types
  (`HttpRequestException`, `SocketException`, `TimeoutException`, …); let
  everything else propagate as a failure result.
  Verify: a fake provider throwing `InvalidOperationException` must not
  persist contact/channel (ties into IMP-8's negative-side-effect assertions).

- **IMP-5 [medium]** `OutboundConnectionWorkflow.cs:268-273`
  — read-then-write race: `SqliteChannelRepository.SaveDirectAsync:212-244` is
  check-then-insert on a fresh `DbContext`, no upsert. Two concurrent
  `ConnectAsync` calls for the same invitation both miss `GetDirectByIdAsync`
  and the loser throws `DbUpdateException` (escapes as exception, not
  `DomainResult`). Window is narrow — `IsProbing` serializes within one dialog;
  reachable via two dialogs or a dialog racing an inbound path.
  Fix: upsert semantics in `SaveDirectAsync` (or catch `DbUpdateException` in
  `PersistOutboundIntentAsync` and treat as existing-channel success).
  Verify: unit test for `SaveDirectAsync` called twice with same deterministic
  `ChannelId` is idempotent.

- **IMP-6 [medium]** `Percolator.Desktop/Features/Chats/Services/ConversationStateService.cs:113-135,473-528`
  — pin-flip vs in-flight fetch ordering race (concurrency). `SetPinnedAsync`
  persists then publishes `ConversationPinChanged` synchronously; the handler
  posts flip+`SortInPlace` on the UI thread. A fetch that read `IsPinnedAsync`
  before the write can commit after the handler's post — `existing.IsPinned =
  wanted.IsPinned` (:523) reverts the flip with no correcting event.
  `_loadGeneration` guards load-vs-load, not event-vs-load. Note: `IsMuted`
  has the identical pre-existing race (:522) — pin cloned a racy pattern, so
  fix both or neither.
  Fix: simplest correct — have the pin/mute handlers trigger a coalesced
  `TriggerReload()` instead of surgical posts (the reload reads the
  just-persisted setting), or sequence-stamp the event and compare at commit.
  Verify: interleaved test — start fetch, pin mid-flight, commit, assert
  `IsPinned` reflects the write.

### Batch 3 — spec-gaps & hygiene (T3)

- **IMP-7 [spec-gap]** `Percolator.Desktop/Features/Transports/Services/DesktopInboundConnectionWorkflow.cs:50-55`
  — timer target re-discovered heuristically: `GetDirectChannelsByPeerAsync`
  spans *all* relays + `OrderByDescending(LastActivityUtc).FirstOrDefault()`.
  A peer with an older Active channel on a second relay could get the
  `ExpirationTimerUpdateDto` stamped on the wrong channel. The inner
  `InboundConnectionWorkflow` computes the exact `ChannelId` (:116) but
  returns `DomainResult<bool>`.
  Fix: change accept result to carry the activated `ChannelId` (or recompute
  `ChannelId.DeterministicForDirect` in the facade) and use it directly.
  (The read-through-write-repo half of this finding was rejected — reads via
  `IChannelRepository` are the established pattern.)

- **IMP-8 ⛔ DECIDE** `OutboundConnectionWorkflow.cs:324-336`
  — `IsTransientNetworkError` classifies `PREKEY_BUNDLE_NOT_FOUND` as
  transient → staged `PendingOffline`. "Not found" is likely terminal (peer
  never published / withdrew), so the row can sit pending forever with no
  user-visible distinction from a genuine timeout.
  Options: (a) leave as-is — pending is honest since bundles can be published
  later and there's no retry cost; (b) map NOT_FOUND to a distinct
  terminal-ish status the sidebar can render differently. Recommend (a) with
  a code comment; decide per product intent.

- **IMP-9 [low]** `ConversationStateService.cs:592-612`
  — N+1 sequential reads per reload: `2N+G` awaits (per-row mute+pin vault
  reads, per-group scope+profile query). Mute loop pre-existing; this diff
  added the pin reads and upgraded avatar calls from hint-hit (zero IO) to
  always-query. Reloads fire per `ChannelPayloadAppendedEvent`/`ChannelMessagesReadEvent`.
  Fix: batch — single prefix scan for `Chat.Pin.{owner}.*`/`Chat.Mute.{owner}.*`
  into HashSets before the loop, or `Task.WhenAll` the per-row reads; run the
  G avatar calls in parallel too.
  Verify: count `GetAppSettingAsync` calls in a fetch test with K rows → 2
  prefix reads, not 2K.

- **IMP-10 [low]** `Percolator.Desktop/Common/Services/GroupAvatarCache.cs:42-55`
  — deliberate correctness trade (hint could shadow a changed reference) but
  the doc comment calling the profile read "a cheap local read" understates
  O(G) scope+SQLite-query fan-out per reload. The refHash check (:55) runs
  after the query, so the read is unavoidable under current keying.
  Fix: fix the comment; optionally pass the already-fetched profile/avatar
  reference from the conversation query if `ConversationSummaryReadModel` can
  surface it (avoids the redundant per-group re-query).

- **IMP-11 [informational]** `ChatViewModel.cs:867`
  — pre-existing `_ = RefreshSafetyNumberStateAsync(CancellationToken.None)`;
  the new PropertyChanged subscription adds triggers (4 filtered props) so it
  fires modestly more often. Local read only, idempotent — leave, or gate
  behind a cheap "value actually changed" check.

### Batch 4 — test coverage (T4)

- **IMP-12** `Percolator.Desktop.Tests/Features/Chats/ConversationStateServiceTests.cs`
  — pin path wired (`_pinChanged` Subject, `IsPinnedAsync` stubs) but zero
  coverage. Add tests: persisted pin seeds `IsPinned`; canonical
  pinned-first-then-recency ordering; `ConversationPinChanged` flips +
  re-sorts the live row; other-persona pin event ignored (mirroring the mute
  isolation test at :327). Same file: wrong-owner `DirectChannelActivatedEvent`
  variant (D5) — assert no mutation when `OwnerIdentityId != _personaId`.

- **IMP-13** `Percolator.Application.Tests/Connections/OutboundConnectionWorkflowTests.cs:358-381`
  — `FakeHandshakeService` records nothing. Add call-count + captured-args
  recording; assert exactly-once with the fetched bundle/initial payload on
  success, and zero calls on the transient path. Also extend the negative
  tests (:188-255) to assert no `PeerContact`/`DirectChannel`/`DirectChannelCreatedEvent`
  side effects — early-persistence regressions currently pass green.

- **IMP-14** covered by IMP-1's verification test (composer pending→connected
  transition), plus a `ChatViewModel`/`ChatView` pending-banner live-clear
  assertion — current tests only prove the *initial* gate
  (`ChatViewModelTests.cs:530`, `ChatComposerViewModelTests.cs:555`).

## Rejected candidates (for the record)

- `IChannelRepository` read in `DesktopInboundConnectionWorkflow` — reads via
  the domain port are the established pattern everywhere (ChatService,
  ChatPayloadHandler, SafetyNumberNoticeService, …); not a CQRS violation.
- "Off" removal from `DisappearingTimerOption.All` — documented policy in
  `ui-improvement.md` §UI-4 and `InspectorModels.cs` doc-comment; `null`
  stays valid on the wire, Desktop just never offers it.
- `ToggleChatsSidebar` TOCTOU, `SetChatsSidebarOpen`-vs-`ToggleInspector`
  asymmetry, Ctrl+B conflicts, `:is(Window)` icon wiring, `generate_icon.py`,
  persona teardown — all verified clean.
- `RegisterDirectConversation`'s `ChannelId.New()` synthetic id — no
  production callers; dead path.
- `ConversationPinStateService` writing `string.Empty` on unpin — bounded
  orphans, low severity.

## Pre-existing drift noted (not diff regressions)

- `spec/UiStateService.spec.md:52` describes a `PeerConnectionStateService`
  owning staged outbound state — that service has never existed; after UI-3
  the scenario text is even staler (pending rows are now persisted
  `PendingAcceptance` channels owned by `ConversationStateService`). Update
  opportunistically.
- The old sidebar's `[VIEW-005]` comment claimed `ItemsRepeater` while using
  `ItemsControl` inside `ScrollViewer` (non-virtualized); the rewrite kept the
  same pattern — flag for a future virtualization pass if conversation counts
  grow.

## Execution rules

1. One IMP item per commit; run the listed verification before moving on.
2. Batch order: 1 → 2 → 3 → 4. IMP-6 should land before IMP-9 if both touch
   `FetchConversationsAsync` in the same session (same-file churn).
3. IMP-8 is the sole human decision; everything else is mechanical.
4. `ui-improvement.md` and this file are working artifacts — delete ahead of
   merge per the `group-polish` convention.
