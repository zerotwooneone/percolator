# UI Refinement Tickets (ui-refine)

Polish pass over the Desktop shell (items 1–6, 9–13) and the Simulator (items 7–8).
Each ticket is self-contained: exact files, exact changes, done-when criteria.
All `NerdGlyph` codepoints below were verified against the bundled font cmap
(`Assets/Fonts/FiraCodeNerdFontMono-Regular.ttf`).

## Refinement Status Gate
- [x] Lens 1: Scope & Feature Slice Framing (Status: Approved)
- [x] Lens 2: Onion Architecture & Primitive Obsession (Status: Approved)
- [x] Lens 3: Threat Modeling & Security Posture (Status: Approved)
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design (Status: Approved)
- [x] Lens 5: Cross-Layer Infrastructure Alignment (Status: Approved)
- [x] Implementation Gate: UNLOCKED (Lenses 1-5 approved)

**Ordering:** implement item 2 first (everything else uses `Button.icon`), then
9/10/13/14, 4+5+15, 11+12+16, 1, 3+6, and 7+8 last.

---

## Implemented tickets (complete)

All 16 tickets are implemented and committed on `ui-refine` (`9f245003..HEAD`;
the per-ticket specs below were condensed after completion).

- **T1** — invite-as-admin crown in the group invite flyout (`7c36cba5`).
- **T2** — canonical `Button.icon`/`ToggleButton.icon`/`icon rail`/`icon compact`
  styles; all chrome migrated; `shell-icon`/`pill-edit`/`header-inspector-toggle`
  styles deleted; STYLE-010/VIEW-010 governance rules added (`649ab4c6`).
- **T3/T6** — inspector epoch pill and chat-header disappearing-timer chip
  removed; `ChatViewModel` dropped the dead `IGroupProfileQueryService`/
  `IInspectorActionService` deps; query services kept for remaining consumers
  (`79a6b082`).
- **T4/T5/T15** — collapsible transfer strip (chevron header, summary text,
  `MaxHeight=220` scroll), per-row glyph actions (pause/resume/cancel/
  reveal/open-folder/dismiss), session-scoped persisted dismissals via
  `TransferDismissalService`, dismiss-all broom, and `LauncherService`
  reveal/open hardening (`9bb1376b`).
- **T9/T10/T13/T14** — `AccountGroup` codepoint fix + `AccountMultiplePlus`
  for create-group, `icon rail` rail sizing, conversation-row border removal,
  mute `BellOff` + `RelativeTimeConverter` timestamps (`9afecf7d`).
- **T11/T12/T16** — `HostPort` relay-title fallback, emoji→`NerdIcon` sweep
  (composer, bubble hover pill, pending banner, banner ✕), DM sender-name
  suppression via `ChatBubbleVisualState` `:dm` pseudoclass (`350f7a69`).
- **T7** — simulator Transfers tab: session-keyed diff refresh, 1s poll gated
  on tab selection (`IsPollingActive` via `OneWayToSource`), accept/pause/
  resume/cancel/stop-seeding row actions, opt-in `AutoAcceptConfig` with
  `_autoAcceptedIds` dedup (`33c38de4`).
- **T8** — simulator introductions: `IntroducePeerAsync`/`RespondTo` enum
  facade surface, `IPeerIntroductionConsentQueryService` (scoped CQRS read),
  PENDING PEER INTRODUCTIONS section, composer introduce flyout,
  `IntroducePeer`/`RespondToIntroduction` scenario steps + shipped
  `09-introductions.json` (`33c38de4`).

Verification: `Percolator.Desktop.Tests` 662+663 green and
`Percolator.Simulator.Tests` 29+32 green on both TFMs, including the
`09-introductions.json` end-to-end replay.

## Testing matrix (Lens 4)

Desktop tests live in `Percolator.Desktop.Tests`, simulator tests in
`Percolator.Simulator.Tests` (T7/T8), both mirroring source paths (NUnit +
FluentAssertions + Moq). Assert **observable state** — collections, computed
props, captured command arguments — never private details, never
mock-invocation counts (except the explicitly idempotent paths marked below),
never serialized-string equality.

- **T1 invite-as-admin** — `InviteAsync` passes `ChannelRole.Admin`/`.Member`
  into the captured `InviteGroupMemberCommand.Role` (state assertion, not a
  call count); success removes the candidate + raises the role toast, failure
  sets `ErrorMessage`; `_isInviteBusy` blocks reentry (idempotency — a second
  overlapping call while the first is in flight does not issue a second
  command).
- **T4 `FileTransferItemViewModel` state matrix** — parameterized `[TestCase]`
  over every `TransferSessionState` asserting `CanDismiss` (Completed/Failed/
  Cancelled only), `HasLocalOutput` (when `LocalRootPath` present, both
  sender + receiver roles), and `ShowProgress` (false on terminal states).
- **T4 dismissal** — `TransferDismissalService`: `DismissAsync`/`DismissManyAsync`
  → `GetDismissedAsync` returns ids and a *fresh* instance (session-restart
  simulation) reloads them; `PruneAsync(liveIds)` drops absent ids, keeps
  live ones; a corrupt stored value (bad GUID) is skipped, not fatal.
  `ChatViewModel`: dismissed ids absent from `Transfers` after refresh;
  dismissing the last row flips `HasActiveTransfers=false` and updates
  `TransfersSummaryText` (stale-state regression).
  Cross-channel safety: refreshing channel A must **not** prune a dismissed
  id belonging to channel B while `GetAllTransfersAsync` still returns it
  (asserts `PruneAsync` received the unfiltered id set).
- **T4 launcher guards** — `RevealInFileManagerAsync`/`OpenDirectoryAsync`
  return `false` for UNC (`\\`, `//`), unqualified, quoted, control-char, and
  non-existent paths — guard assertions only, no process spawn. Extract
  `internal static ProcessStartInfo BuildRevealStartInfo(string path)` so the
  Windows success path is assertable without spawning: single
  `/select,<path>` argument, `UseShellExecute=false`.
- **T5 summary/collapse** — `UpdateTransfersSummary` string matrix:
  1 item → `1 transfer`; in-flight speed → `N transfers · x/s`; all-terminal →
  `N completed`; first-load all-terminal → `IsTransfersExpanded=false`;
  a new/pending arrival in a collapsed strip → expanded.
- **T7 sim transfers** (`Percolator.Simulator.Tests`) — refresh diffs
  `Transfers` by `SessionId` (add/update/remove); folder picker →
  `AcceptFileTransferAsync` receives the chosen `RootDirectoryPath`;
  `TryAutoAcceptPendingAsync` with config + pending rows accepts each
  id once across consecutive ticks (idempotency — `_autoAcceptedIds`); a
  failed accept removes the id so the next tick retries; config null → no
  accepts (folder gate); `IsPollingActive=false` suppresses refresh.
- **T8 sim introductions** (`Percolator.Simulator.Tests`) —
  `RefreshRequestsAsync` populates `Introductions` from the facade query;
  `PersonaIntroductionConsentRequestedEvent` adds a row, Allow/Decline
  resolves and removes it (consent round-trip); `AllowIntroductionCommand`
  issues `IntroductionConsentDecision.Allow` on the captured facade arg.
  Scenario runner: `IntroducePeer` + `RespondToIntroduction` steps execute
  against the harness (required by T8 step 7).
- **T14 timestamp** — `RelativeTimeConverter.Format(timestamp, now)` pure
  matrix: same day → `"t"`-style time; same-year → `"MMM d"`; older →
  `"MMM d, yyyy"`; `Convert` on non-`DateTimeOffset` → `""`. Pin culture in
  the test (set `CultureInfo.CurrentCulture` in `[SetUp]` or compare against
  `CultureInfo.CurrentCulture`) — `"t"` formatting varies by OS locale
  (`2:39 PM` vs `14:39`).
- **T15 batch dismiss** — `DismissAllCompletedAsync` removes every `CanDismiss`
  row and persists via one `DismissManyAsync`; active rows untouched.
- **T16 DM author header** — `RecomputeAuthorHeaders` sets `IsDirectMessage`
  in DMs (not groups); `ChatMessageBubbleState.Derive` adds the
  `DirectMessage` flag; `ShowAuthorHeader` clustering unchanged.
- **T2/T12/T16 XAML backstop** — run the existing headless
  `DesktopContainerAndViewSmokeTests`/`MixedRows` sweep: no broken style
  selectors (including the new `:dm` rule), missing `NerdGlyph` enums, or
  unresolvable `ControlTheme` references.
- **DI resolution backstop** — `DesktopContainerAndViewSmokeTests` covers
  end-to-end Stage-2 DI resolution for `ChatViewModel` (now injecting
  `ILauncherService` + `ITransferDismissalService`) and
  `ProfileInspectorViewModel` (`IToastService` added,
  `IGroupEpochQueryService` dropped) — a missed registration fails there.
- **Fault tolerance** — per-item failures inside `ReconcileTransfers`,
  `DismissManyAsync`, and `TryAutoAcceptPendingAsync` must not abort the batch:
  a bad model/failed accept is logged/skipped and remaining items still
  process.

---

## Cross-cutting notes

- Files carry "SPECIFICATION GOVERNANCE" headers — update `spec/View.spec.md`,
  `spec/ViewModel.spec.md`, `spec/Style.spec.md`, and `spec/CodeBehind.spec.md`
  (`LauncherService.cs` carries that governance header) alongside their
  views/VMs/services.
- `shell-flow.md` mentions the epoch badge (~L117), header timer (~L72), and the
  transfers strip (~L81/L110) — keep it in sync (tickets 3, 5, 6).
- Every new `NerdGlyph` codepoint has been verified against the bundled font's
  cmap (including `ArrowUp`/`ArrowDown`/`Attachment`).

## Review findings (net-diff-code-review, `9f245003..c50f7e00`)

Retrospective review over the 9 implementation commits (64 files, +2718/−459).
Two-stage scan: slice-by-slice flagging, then adversarial verification of each
candidate against HEAD context, spec exemptions, and test coverage. All tests
green on both TFMs at review time (Desktop 662+663, Simulator 29+32).

### Closer Look

All findings resolved — see "Remediation pass" below.

### Fixed inline during review

- `TransferDismissalService.GetDismissedAsync` returned the live internal
  `HashSet<TransferSessionId>` typed as `IReadOnlySet` — a [UISS-005]
  read-only-projection semantic gap (a held "snapshot" silently changed as
  dismiss/prune mutated it). No reachable race today — every consumer is
  UI-thread-confined via `ConfigureAwait(true)` — but the contract now matches
  the type. Fixed in `c50f7e00` (returns `_dismissed.ToHashSet()`).

### Disproven candidates (verified non-issues)

- `SendIntroductionAsync` double-send — `[RelayCommand]` generates
  `AsyncRelayCommand` with `AllowConcurrentExecutions=false`, matching every
  sibling command in the sim VMs. The missing domain-side pending-consent
  dedupe is pre-existing (affects the desktop path identically); not a diff
  regression.
- `{Binding Transfers.Count}` / `!Transfers.Count` int-to-bool visibility
  bindings — identical pre-existing convention in
  `PersonaExchangesTabView.axaml`, `PersonaInboundRequestsTabView.axaml`, and
  three other sim tab views.
- `_ = _transferDismissal.PruneAsync(...)` fire-and-forget — established
  `_ =` convention (10+ sites in the VM); failure mode is bounded (stale
  persisted ids, no dismissal resurrection).
- `TabItem.IsSelected` `OneWayToSource` → `IsPollingActive` — generated
  writable property on a settable styled property; ctor eager-load matches the
  sibling-tab convention.

### Verified clean (no finding)

- `LauncherService` — UNC/`//`/quote/control-char/fully-qualified guards;
  `explorer.exe /select,<path>` passed as a single `ArgumentList` entry with
  `UseShellExecute=false`; `OpenDirectoryAsync` hardened to directories-only
  (closes the fall-through-to-`Process.Start(file)` latent bug).
- `ChatViewModel` transfer orchestration — `_transfersLock` used correctly;
  `PruneAsync` runs against the unfiltered session set; refresh triggers
  marshal via `ObserveOnCurrentSynchronizationContext`.
- Invite-as-admin role plumbing, `:dm` bubble pseudoclass ordering,
  `RelayEndpoint.HostPort` fallback, scenario-runner introduction steps, and
  the `IPeerIntroductionConsentQueryService` scoped-registration workaround for
  the `ports.Resolve` `*Repository` gate.

### Residual notes (accepted, not findings)

- `PersonaTransfersTabViewModel` auto-accept runs after the `finally` that
  clears `IsBusy` — accept latency isn't reflected in the busy flag. Harmless.

### Remediation pass (follow-up review)

A second review round identified three real bugs the first pass had classified
as non-issues. All fixed, with the previously-missing VM coverage added:

- **Concurrency — `TransferDismissalService` `_dismissed` HashSet race.**
  The earlier "UI-thread confined" verdict was wrong: every method uses
  `ConfigureAwait(false)` and `PruneAsync` is fired-and-forgotten, so first-load
  `EnsureLoadedAsync` population and post-await `RemoveWhere`/persist
  continuations can run on pool threads concurrent with UI-thread access.
  Fixed: all methods now serialize through a `SemaphoreSlim _gate`, which also
  closes the first-call `EnsureLoadedAsync` race.
- **Launcher — `BuildRevealStartInfo` quoting.** `ArgumentList` quotes the
  entire `/select,<path>` arg when the path contains a space; explorer.exe does
  not recognize a quoted switch and silently falls back. Now emits the
  canonical `Arguments = /select,"<path>"` form (safe — path validation already
  rejects quotes, control chars, and UNC prefixes). Regression test added.
- **Sim — `TryAutoAcceptPendingAsync` unguarded accept.** A throw from
  `AcceptFileTransferAsync` skipped the `_autoAcceptedIds.Remove`, aborted the
  remaining rows (violating Lens-4 fault tolerance), and escaped into the R3
  `SubscribeAwait` — permanently killing the 1s poll. Now wrapped per-row with
  `catch (Exception) when (not OperationCanceledException)`.
- **Test-gap closed.** `Percolator.Simulator.Tests/PersonaInspector/` now has
  `PersonaTransfersTabViewModelTests` (SessionId diffing, accept-once idem-
  potency, failure retry, throw fault-tolerance, folder gate, FakeTimeProvider
  poll suppression — the poll loop is testable via a new `TimeProvider?` ctor
  seam) and `PersonaInboundRequestsTabViewModelTests` (introductions
  population, Allow/Decline decision passthrough, failure error surface).
- **UX — silent auto-accept checkbox.** Clicking it before a folder pick
  silently snapped back unchecked; the checkbox is now disabled until
  `HasAutoAcceptFolder`.
