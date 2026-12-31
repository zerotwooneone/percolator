# Code Review Plan — Net-Diff Audit of `main` (`4899f202`..`238349f5`)

Branch: `code-review` (worktree `code-review`, forked from `main` @ `238349f5`)
Net scope: **448 files changed, +32,909 / −3,461** across 116 commits.

This plan supersedes the commit-by-commit ticket structure. The unit of review is the
**net diff at HEAD**, sliced by subsystem — code that was later fixed or deleted is not
re-reviewed, merge seams are resolved in the net state, and cross-commit interactions
are visible.

## Deliverable: one "Closer Look" shortlist

The only output is a shortlist of places a human must inspect, appended to
**§ Closer Look shortlist** at the bottom. Format per entry:

```
- [blocker|high] `path/to/file.cs:LINE` — why it matters (invariant/spec ID).
  Check: <the specific question a human must answer>
```

No per-slice summaries, no bookkeeping. Anything that does not survive Stage 2 is dropped.

## Review workflow

1. **Stage 1 — high-bar scan (per slice, parallelizable).** Read the slice's invariant
   card(s) in § Invariant cards, then the slice's net diff
   (`git diff 4899f202..238349f5 -- <scope paths>`). Flag ONLY:
   - concrete correctness, concurrency, security, or privacy risks;
   - clear violations of a hard invariant (`INV-*`, `DEC-*`, `DEP-*`, `SYS-*`, `HAZ-*`,
     `[VM-*]`, `[R3-*]`, `[UISS-*]`, `[REPO-*]`, anti-shortcut rules 1–16);
   - suspicious workarounds or high complexity where intent is unclear.
   Explicitly FORBIDDEN: style nits, naming, doc tweaks, low-severity items, anything
   already flagged-and-dispositioned in § Mechanical pre-audit.
2. **Stage 2 — adversarial self-verification.** For every Stage-1 candidate, read the
   surrounding code at HEAD and the *exact* spec clause, then try to disprove it
   ("already guarded by a caller?", "explicitly allowed by `DecisionRegister.md`?",
   "covered by the rule's stated exception?"). Drop anything disproven, with a one-line
   reason, into the slice's **Disproven** list.
3. **Emit the shortlist** from survivors only.

When a net-diff hunk looks suspicious and intent matters, consult `git log -p --follow
-- <file>` for that file only — do not review commits wholesale.

## Excluded noise (pre-triaged — do not review)

- Deleted-at-HEAD docs: `Percolator.Relay/internet-hardening-tickets.md`,
  `Percolator.Relay/linux-relay.md`, `Percolator.ApplicationIntegrationTests/implementation-plan.md`
  (the three highest-churn files in the range; all gone).
- `.gitignore`, `.agents/skills/fluentassertions/.gitignore`, `source/Percolator.sln`
  (assembly adds only).
- All `*.md` plan/README/doc churn inside project dirs except the 4 spec-register files
  assigned to SL-11.
- Test/debug artifacts: `diag*.log`, `test*.txt`, `test-dht-probe*.ps1`.

## Mechanical pre-audit (already run — do NOT re-grep)

Flags below are candidates, not findings. Each has a triage note; the verifier confirms
or drops them during the owning slice's Stage 2. Production-code flags matter; test-harness
flags only matter if they mask real behavior.

### magic sleeps / timing (`Task.Delay`, `Thread.Sleep`) — rule 15, `[VM-007]`, `[R3-012]`

| Location @ HEAD | Triage |
|---|---|
| `ApplicationIntegrationTests/Hosting/RelayExecutableLifecycleIntegrationTests.cs:131` (`Task.Delay(200)`) | Real-process relay boot — rule-15 exclusion plausible; verify it awaits a physical condition, not a guess. |
| `…/RelayExecutableLifecycleIntegrationTests.cs:178` (`Task.WhenAny` + 15 s) | Timeout guard, fine if it's only a ceiling. |
| `…/Hosting/RelayOpsSnapshotIntegrationTests.cs:161` (`Task.Delay(150)`) | Check whether it waits for a counter that has a deterministic signal instead. |
| `Infrastructure/Maintenance/RelayPendingRegistrationPruner.cs:75,88` | `_timeProvider`-virtualized — compliant pattern. |
| `Relay/Adapters/Hosting/RelayOpsSummaryLogger.cs:60` | `_timeProvider`-virtualized — compliant. |

### DI / service-locator-shaped resolutions — rule 9, `[VM-004]`, `[REPO-001]`

| Location @ HEAD | Triage |
|---|---|
| `Infrastructure/Transport/KestrelPeerTransportServer.cs:101` (`_serviceProvider.GetRequiredService<IPreAuthRateLimiter>()`) | **Highest-value flag.** An `IServiceProvider` held inside a transport adapter. Verify whether composition constraints force it (inner `WebApplication` per `DEC-RELAY-INNER-WEBHOST-KESTREL`) or whether it is a service-locator evasion. |
| `Desktop/Features/Chats/Services/ChatComposerViewModelFactory.cs:13-15` (`IServiceProvider` field) | Comment claims it is the deliberate single seam for a per-channel factory ([VM-009] factory pattern). Verify it is truly confined and documented. |
| `Desktop/Common/Session/DesktopSessionServiceCollectionExtensions.cs:125-127` | DI registration lambdas — legitimate composition code. |
| `Relay/Composition/ServeComposition.cs` (~10 sites), `Infrastructure/DependencyInjection/RelayServerServiceCollectionExtensions.cs:47-48`, `Sqlite/.../SqliteServiceCollectionExtensions.cs:220-221` | Composition roots — `GetRequiredService` is correct here. |
| `ApplicationIntegrationTests/Harness/TestRelayServer.cs` (~15 sites incl. `boot.Services.GetService`, `relay.Services.GetRequiredService`) | Test harness wiring — verify none of these *mutate* relay state (rule 13 bans transport bypass for operations; read-only inspection is different). |
| `ApplicationIntegrationTests/Hosting/PendingRegistrationLifecycleIntegrationTests.cs:52,54,75,130`, `RelayOpsSnapshotIntegrationTests.cs:54,73,108` | Same read-only-vs-mutation check. |
| `Desktop.Tests/Features/Chats/*` `IServiceProvider` fields resolving `EmojiPickerViewModel` | Test-side container use; check it isn't papering over a missing factory ([VM-009]). |

### bare catches — rule 6

| Location @ HEAD | Triage |
|---|---|
| `…/Hosting/RelayExecutableLifecycleIntegrationTests.cs:188` `catch (UnauthorizedAccessException) { }` | Test teardown — acceptable if cleanup-only. |
| `…/Hosting/RelayOpsSnapshotIntegrationTests.cs:43` `catch { }` on `Directory.Delete` | Same; cleanup-only acceptable. |

### unbounded `new MemoryStream()` — Workflow B memory checklist

| Location @ HEAD | Triage |
|---|---|
| `Apps.Chat/Features/Media/RelayedAttachmentUploadService.cs:179` (`staged`) | **Check hard:** does an unbounded attachment stream get buffered wholly in RAM? `SYS-STREAM-AEAD-CHUNKED-TRANSFER` expects O(1) streaming. |
| `Apps.Chat/Features/Groups/AvatarImageSanitizer.cs:43` (`buffer`) | Bounded if input image is size-gated upstream — verify the gate. |
| `Desktop/.../GroupCreationDialogViewModel.cs:328`, `ProfileInspectorViewModel.cs:892`, `DesktopInspectorActionService.cs:133` | Image downscale buffers — verify upstream size caps. |
| 11 hits under `*.Tests`/`TestDoubles` | Test data — drop. |

### unyielding loops — Workflow B loop checklist

| Location @ HEAD | Triage |
|---|---|
| `Apps.Chat/Features/Groups/AvatarImageSanitizer.cs:200` `while (true)` | Verify guaranteed progress/exit bound. |
| `Infrastructure.Postgres/.../PostgresPendingMailboxRegistrationRepository.cs:80` `while (true)` | Retry/paging loop — verify break conditions and no spin. |
| `Infrastructure/Transport/Endpoints/UnauthenticatedDeliveryEndpoint.cs:848` `while (true)` | Likely `MoveNext` stream loop — verify it awaits, not spins. |
| `Infrastructure.Tests/Plugins/Chat/SqlChatMessageQueryServiceTests.cs:182` `while (true)` | Test poll loop — check for a real timeout. |

### other greps that came back clean

- `#pragma`, `TODO`/`HACK`/`FIXME`, in-code QMS tags (`Implements DEP-`, `Req:`): **zero hits** in added code.
- `= null` defaults: all hits are optional value parameters in test doubles / options
  records, not required-dependency evasion (rule 1 clear at diff level — still spot-check
  `TestRelayServer` / `TestNetworkTopology` ctor defaults during SL-9).

### high-churn files (touched by ≥4 commits — thrash/fragile-seam indicators)

`ChatMessageBubble.axaml` (9), `ChatTranscriptScrollEngineTests` (9), `TestRelayServer.cs` (9),
`ServeComposition.cs` (8), `AuthenticatedRelayEndpoint.cs` (6), `ChatViewModel.cs` (6),
`docker-compose.yml` (5), `Program.cs` (5), `Relay/Design.md` (5), `ServeEnvBinder.cs` (5),
`ChatTranscriptView.axaml(.cs)` (5), `TestDoubles.cs` (5). Deleted docs excluded (see § Excluded noise).
→ Prioritize these inside their slices; repeated rework signals a fragile seam.

---

## Invariant cards (distilled — open full spec ONLY to confirm a suspected violation)

### Card U — Universal (every slice)

From `.agents/skills/anti-shortcut-discipline/SKILL.md` (16 rules) + QMS principles:

- **Deps:** required collaborators non-nullable ctor params, no `= null` (r1); no
  `IServiceProvider`/service-locator in domain/app services (r9).
- **Realism:** no fake/`Task.FromResult` outward adapters; every outward adapter needs a
  happy-path round-trip test; fail fast on missing preconditions, no synthetic aggregates (r3).
- **Scoping:** fanouts iterate owned contacts/joined channels only (r4); no cross-host RAM
  peeking or remote DI access (r2, r13); no coordinator side-channel state (r14).
- **CQRS:** reads use `*QueryService` flat DTOs — domain repos are write-only (r8).
- **Durability:** outbound payloads stage as `OutboxJob` before dispatch (r11, `DEC-OUTBOX-FIRST`).
- **Reactive:** `.Subscribe` anchored `.AddTo(ref Disposables)` (r10); deterministic signal
  awaiting, no magic sleeps (r15); `IDbContextFactory` injected directly — no captive-scope
  facades (r16, `[REPO-001]`).
- **Tests:** capability containment not `HaveCount(N)` (r12).
- **QMS:** zero in-code requirement tags; requirement IDs live in spec registers only.

### Card D — Desktop (`Percolator.Desktop`, `*.Desktop.Tests`, `*.Desktop.Generators`)

- **Purity:** VMs contain zero Avalonia types/pixels/`Window` [VM-002]; dialogs via injected
  dialog service [VM-014], [CB-007]; code-behind is imperative view mechanics only [CB-001],
  Loaded/Unloaded + Attached/Detached pairing [CB-004].
- **DI:** mandatory ctor DI [VM-003], child VMs via injected factories [VM-009].
- **State:** `[ObservableProperty]`/`[RelayCommand]` only [VM-005]; CQRS read projections
  [VM-006]; shared state only via UI-state services mutated on-UI-thread
  [VM-017]/[UISS-002]; computed props over one-off converters [VM-015].
- **Reactive:** anchor to `ref Bag` [R3-005]; marshal off-thread sources via
  `.ObserveOnUIThread()`/`.ObserveOnCurrentSynchronizationContext()` [R3-011]; disposal of
  projected items [R3-009]; `SelectAwait` with explicit `AwaitOperation` + forwarded ct
  [R3-010]; `FakeTimeProvider` for timers [VM-007]/[R3-012].
- **State services:** justify cross-VM sharing [UISS-001]; lock all state [UISS-003]; publish
  outside locks [UISS-004]; read-only public projections [UISS-005]; subjects for ephemeral
  events, RRP for continuous state [UISS-006]; persona/session teardown clears state
  [UISS-007]; deterministic disposal [UISS-009].
- **XAML:** `x:DataType` on roots + DataTemplates [VIEW-001]/[VM-018]; compiled ancestor
  casts [VIEW-002]; semantic Fluent tokens `{DynamicResource}` [VIEW-004]/[STYLE-004..008];
  text trimming in `*`/`Auto` cells [VIEW-007]; virtualization constraints [VIEW-005].
- **Tests:** state-based asserts, never `Received(N)`/`Verify()` [VM-010]; delete
  property-setter/`Task.Delay`/`HaveCount` tests [VM-011]; in-memory runner unless real
  dispatcher needed [VM-012]; mandatory suite for logic-bearing VMs [VM-013].

### Card A — Application + Hosting engine

- `INV-PAYLOAD-OPACITY` — plugin payloads are opaque `AppId`-tagged bytes.
- `INV-CQRS-SEPARATION` — writes via aggregates/repos; reads via flat query services.
- `INV-CHANNEL-SERIALIZATION-GATE` — per-channel async lock around ratchet pipelines;
  unrelated channels proceed in parallel.
- `INV-PLAINTEXT-ZEROIZATION` — zeroize plaintext/key buffers immediately; logs carry
  sanitized metadata only.
- `INV-APP-EVENT-BUS-DECOUPLING` — `IApplicationEvent` ≠ `IDomainEvent`; async `ValueTask`
  dispatch; subscription/fault registration returns deterministic `IDisposable`.
- `DEC-OUTBOX-FIRST` — persist before transmit, always.
- `DEC-PRECRYPTO-REPLAY-FILTER` — replay/rate checks before asymmetric crypto.
- `DEC-OUT-OF-BAND-FAULT-ISOLATION` — subscriber faults go out-of-band, never republished
  to the bus (`HAZ-BUS-RECURSIVE-EVENT-STORMS`).
- `DEC-GENESIS-BLOB-TENANCY` — genesis avatar upload precedes channel persistence;
  tenancy delegated to initiating owner with exactly one active mailbox binding.
- Lifecycle engine (`Application/Hosting`): ordered steps, reverse teardown, gating by
  step inclusion — never inside a step (relay `INV-RELAY-ORDERED-LIFECYCLE` realization).

### Card R — Relay host (`Percolator.Relay*`)

- `INV-RELAY-ENV-ONLY-CONFIG` — all config via `PERCOLATOR_RELAY__*` env; fail-closed on
  missing/malformed; no config files, no secret defaults.
- `INV-RELAY-SECRET-FILE-GATE` — secrets only as file paths; reject `mode & 0o077 != 0`;
  exact-length reads; zeroize buffers in `finally`; inline secret env rejected.
- `INV-RELAY-IDENTITY-UNDERKEYS` — identity re-derived from mounted pubkey; optional
  `RELAYIDENTITYID` pin must match; fail closed before transport binds.
- `INV-RELAY-ORDERED-LIFECYCLE` — fixed step order; reverse unwind; feature gating at
  step inclusion, never inside a step.
- `INV-RELAY-ADMIN-CONFINEMENT` — admin composes DB-only slice; zero secrets/transport/
  hosted services; private key never read on admin path.
- `INV-RELAY-COLDPATH-VERBS` — `init`/`identity`/`migrate`/`healthcheck` compose no
  listeners/hosted services; `init` writes `0400`, never overwrites.
- `INV-RELAY-PRIVACY-CLAMP` — `Warning` floor on framework + `Percolator.*` logs;
  identifiers (accounts, tokens, IPs, blob/queue/swarm IDs) prohibited in log templates.
- `INV-RELAY-PENDING-BOUND` — pending-registration cap (`MaxPendingRegistrations`,
  default 1000) + TTL pruner; `Approved`/`Rejected`/`Blocked` latched forever;
  `requested_at_utc` never refreshed.
- `DEC-RELAY-DISCRIMINATED-VERBS` — `CliVerb` discriminated family; decide/list
  unconfusable; exit-code mapping fixed.
- `DEC-RELAY-PERVERB-ROOTS` — `ServeComposition`/`AdminComposition`/`MigrateComposition`
  are the only `IServiceCollection` roots.
- `DEC-RELAY-INNER-WEBHOST-KESTREL` — transport limits apply only inside inner
  `WebApplication`; unset `TransportLimits` fields = option defaults.
- `DEC-RELAY-PERCOLATOR-PART-STAGING` — `.percolator-part` is the shared staging
  vocabulary between writer and orphan sweep.
- `DEC-RELAY-INMEMORY-ONLY-TELEMETRY` — `RelayOpsSnapshot` counters only from real
  `Interlocked` sources; no hot-table queries, no fake constant-zero telemetry.
- `DEC-RELAY-PINNED-IMAGE-DIGESTS` — sha256-pinned base images, self-contained
  `linux-x64`, non-root; secrets staged via `secrets-init` into named volumes.
- Register context: `SYS-BOUNDED-RELAY-QUOTAS`, `SYS-PRE-CRYPTO-INGRESS-PROTECTION`
  (two-tier: per-destination-account buckets for capability-gated; `HMAC(salt,IP)`
  blinded buckets for pre-auth — never raw IPs), `DEC-ACCOUNT-IDENTITY-RANDOM-ACI`
  (random ACI + first-claim `identity_key` pin + `existing_drain_token` re-claim),
  `HAZ-RELAY-IDENTITY-SQUAT`, `DEC-CANONICAL-PORT-RANGE` (5100–5199 only).

### Card C — Apps.Chat (+ Domain.Delivery + PluginSdk events)

- `INV-CHAT-CQRS-AUTHORITY` — channel aggregate is write authority; timelines via
  fast-path queries.
- `INV-CHAT-SENDER-AUTH` — cross-channel/sender authorization guard on every ingress.
- `INV-DUAL-EXPIRATION-GUARD` — disappearing messages enforced in two places.
- `INV-CHAT-INTRO-CONSENT-FLOW` — ask-before-introducing consent before card forwarding.
- `DEC-PAIRWISE-GROUP-INVITES` — group invites delivered over pairwise channels.
- `DEC-BUCKET-PADDING` — stepped padding before encryption (`HAZ-CIPHERTEXT-SIZE-CORRELATION`).
- `DEC-ID-ONLY-REPLIES` — reply refs carry IDs, zero plaintext.
- `DEC-SENDER-LINK-PREVIEWS` — sender-generated previews only (no recipient fetch —
  `SYS-UNTRUSTED-ENDPOINT-*`).
- Group fanout: MRM fanout seals only to distributed sender-key recipients; outbox
  defer bounded to viable pairwise deliveries.
- Domain side: `INV-AGGREGATE-ENCAPSULATION`, `INV-INTERNAL-REHYDRATION` (internal-only
  `Rehydrate`), `INV-PURE-DOMAIN-PORTS`, kernel `INV-TIME-INVERSION` /
  `INV-SECRET-ZEROIZATION` (`ISensitiveSecret` + `IsZeroed`), `DEC-STRUCT-DOMAIN-RESULT`.
- PluginSdk: `INV-APPID-ISOLATION`, `INV-DESCRIPTOR-REDACTION`, `DEC-OOB-BLOB-REFERENCE`.

### Card M — Media & group profile metadata (Apps.Chat Media/Groups sanitizers + blob path)

- `SYS-MEDIA-METADATA-SANITIZATION` / `HAZ-PAYLOAD-METADATA-EXPOSURE` — strip EXIF/IPTC/XMP/
  GPS/device IDs **before** chunking+encryption; no code path may bypass the sanitizer.
- `DEC-MEDIA-EXIF-SCRUBBING` (Infra) — sanitization pipeline placement.
- `DEP-INFRA-LOCAL-BLOB-STORE` — content-addressed, atomic staging, 100 MB blob /
  5 GB cache ceilings as `DomainResult` failures.
- `SYS-STREAM-AEAD-CHUNKED-TRANSFER` — 64 KB chunked AEAD, O(1) memory — no full-blob
  `MemoryStream` staging on the hot path.
- `INV-PLAINTEXT-ZEROIZATION` — avatar/description plaintext buffers zeroized.
- `DEC-GENESIS-BLOB-TENANCY` — genesis uploads via delegated tenancy only.

### Card I — Infrastructure & persistence (incl. Sqlite/Postgres/Windows)

- Port contract invariants: `DEP-INFRA-CONCURRENCY-MODEL` (adapters stateless/reentrant;
  DbContexts single-threaded per op), `DEP-INFRA-DEFENSIVE-SPAN-VALIDATION` (exact-size
  span checks before FFI), `DEP-INFRA-NATIVE-FAULT-TRANSLATION` (native faults →
  `DomainResult`, never crash), `DEP-INFRA-VOLATILE-ZEROIZATION` (`CryptographicOperations.
  ZeroMemory` on key/plaintext buffers).
- Relay store rules: `DEP-INFRA-RELAY-DRAIN-TOKEN-DIGEST` (SHA-256 digests at rest,
  `FixedTimeEquals` + dummy compare on miss, reject degenerate secrets),
  `DEP-INFRA-RELAY-ENVELOPE-TTL` + `DEP-INFRA-RELAY-ENVELOPE-PRUNING` (non-null indexed
  `expires_at_utc`, physical batched sweep emits `RelayQueuedEnvelopesPrunedEvent`),
  `DEP-INFRA-RELAY-ROOT-SECRET-EXCLUSION` (no private keys in operational schema),
  `DEP-INFRA-RELAY-MAILBOX-NOTIFICATION-BROKER` (single broker, one stream per
  account-device, displace-on-new, disconnect on unlink/delete/rotation, reclaim on dispose).
- `[REPO-001..011]`: `IDbContextFactory` direct injection; pure persistence (no event
  publication inside repos); short-lived contexts; explicit tx for multi-table writes;
  rehydrate via factories, never leak EF entities; SQL-side filtering (no
  `ToList().Where()`); paginated bounded reads; no hex/Base64 alloc in DB loops;
  `AsNoTracking` reads; idempotent re-save; structured blobs via proto3 storage messages,
  no hand-rolled binary layouts.
- Provider cards: PG `INV-PG-OPERATIONAL-SCHEMA-ONLY`, `INV-PG-RELAY-SCHEMA-PARITY`
  (snake-case parity), `DEC-PG-FAILCLOSED-OPTIONS`; Sqlite `INV-VAULT-ENCRYPTED-ONLY`,
  `DEC-PINNED-SQLITE-KEY`, `DEC-RELATIONAL-OVER-JSON`.
- `SYS-RESULT-DRIVEN-INGRESS` — no CLR exceptions on the wire hot path.

### Card F — File transfer

- `INV-VERIFY-BEFORE-WRITE` (Merkle-verify piece before disk write),
  `INV-POOLED-STREAM-BUFFERS`, `INV-EPHEMERAL-SESSION-LISTENER` (on-demand sockets,
  atomic teardown on stop/removal/lock — `HAZ-DIRECT-TRANSFER-LISTENER-EXPOSURE`),
  `INV-STANDARD-CRYPTO-ONLY`, `INV-CHANNEL-AUTHORITATIVE-RELAY` (all coordination
  endpoints resolved from local channel state — never peer-supplied without consent:
  `SYS-UNTRUSTED-ENDPOINT-CONSENT`/`SSRF-DENIAL`), `INV-SILENT-OFFER-STAGING`.
- `DEC-DUAL-PLANE-TRANSFER`, `DEC-PRIVACY-GATED-PEX` (RAM-only swarm presence, E2E-only
  candidate signaling), `DEC-TWO-TIER-MANIFEST`.
- Domain: `INV-PORTABLE-PATH-SANITIZATION` (`HAZ-PATH-TRAVERSAL-OVERWRITE`),
  `DEC-CONTIGUOUS-VIRTUAL-STREAM`, `DEC-DOMAIN-SEPARATED-MERKLE`.
- `DEC-CANONICAL-PORT-RANGE` 5100–5199 enforced end-to-end (RH-001/W1 work).

### Card T — Test code (all `*.Tests`, `ApplicationIntegrationTests`, harness)

- `unit-testing.md`: deterministic (no real clock/network/fs in unit tests — `FakeTimeProvider`),
  fakes over deep mocks, AAA, black-box asserts, parameterized tests, test-data factories.
- `[VM-010]` state-based asserts; `[VM-011]` delete-brittle list; `[VM-012]` runner separation.
- Rule 15: signal-await, no `Task.Delay` — except bounded physical-event waits in real-socket
  integration tests.
- Rule 13/14: harness may *inspect* but must not *mutate* node/relay state via DI; no
  coordinator backdoor dictionaries.
- `[REPO-011]`-adjacent: contract-parity test suites shared across providers
  (`DEC-PG-CONTRACT-PARITY-VERIFICATION`).

### Card Sim — Simulator

- Anti-shortcut rules 2/4/5/6/7/13/14/15 dominate: observer isolation via local DB;
  owned-contact fanouts only; autopilot toggle ↔ `ISimulatedPersonaHost` parity; failures
  logged + signaled on `ISimulatorStateBus` (zero bare `catch`); default-GUID vs custom
  nickname discrimination; real gRPC to relay, never `relay.Services` mutation; no
  coordinator state backdoors; deterministic signal awaiting.
- `dc29d673` added UI-thread marshaling for facade events — verify every facade→VM event
  path is marshaled, not just the fixed one.

### Card Q — Spec registers (SL-11 only)

- Meta-specs: `source/spec/qms-spec.md`, `risk-register-spec.md`,
  `system-requirements-spec.md`, `decision-register-spec.md`,
  `deployable-requirements-spec.md`.
- 3-tier symbol rule: zero code symbols in `SYS-*`; inward port interfaces only in `DEP-*`;
  concrete design details only in `Design.md`. Check edits for leaked concrete symbols,
  missing `[Verify:]`/`[Control:]` tags, unregistered hazards.

---

## Slices

Each slice: run `git diff 4899f202d2c3fc4b756092c309c0d5198e20d599..238349f5 -- <paths>`
for its diff; the file counts below are net diff coverage. Stage-1 flags go under
**Candidates**, Stage-2 rejects under **Disproven**, survivors roll up to the shortlist.

### SL-1 — Relay host: composition, lifecycle, secrets, deploy (69 files)

- **Status:** pending
- **Scope:** `source/Percolator.Relay`, `source/Percolator.Relay.Tests`
- **Cards:** U, R, T
- **Focus:** `ServeComposition.cs` (churn 8) vs `DEC-RELAY-PERVERB-ROOTS` +
  `INV-RELAY-ORDERED-LIFECYCLE`/`ADMIN-CONFINEMENT`; `Program.cs` verb dispatch/exit codes
  vs `DEC-RELAY-DISCRIMINATED-VERBS`; env binders + `RelaySecretGenerator` vs
  `INV-RELAY-ENV-ONLY-CONFIG`/`SECRET-FILE-GATE`/`IDENTITY-UNDERKEYS` (atomic 0400 writes,
  base64 tolerance, TOCTOU on secret paths); `RelayOpsSummaryLogger` vs
  `INV-RELAY-PRIVACY-CLAMP`/`DEC-RELAY-INMEMORY-ONLY-TELEMETRY`; Dockerfile/compose/
  `Deploy/` vs `DEC-RELAY-PINNED-IMAGE-DIGESTS` (digest pins, non-root, secrets-init
  staging, `e880c1be` dev auto-registration must stay dev-only).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-2 — Pending-registration moderation & lifecycle engine (26 files)

- **Status:** pending
- **Scope:** `source/Percolator.Application/Hosting`, `source/Percolator.Application.Tests/Hosting`,
  `source/Percolator.Infrastructure/Maintenance`, pending-registration
  repositories/entities/migrations under `source/Percolator.Infrastructure.{Sqlite,Postgres}`
- **Cards:** U, A, I, R (`INV-RELAY-PENDING-BOUND`), T
- **Focus:** bounded backlog + TTL pruner vs `INV-RELAY-PENDING-BOUND` (latch semantics —
  `Approved`/`Rejected`/`Blocked` must survive sweeps; `requested_at_utc` immutable);
  `PostgresPendingMailboxRegistrationRepository.cs:80` `while (true)` loop; moderation
  decision write path vs `SYS-SEALED-SENDER-CAPABILITY-GATING`/`HAZ-RELAY-IDENTITY-SQUAT`;
  pruner/`RelayOpsSummaryLogger` `while (!stoppingToken)` loops have `_timeProvider`
  delays — confirm bounded batch + no spin on error path.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-3 — Transport bounds, rate limiting, STUN, privacy clamp (71 files)

- **Status:** pending
- **Scope:** `source/Percolator.Infrastructure/Transport`, `/Security`,
  `/DependencyInjection`, `source/Percolator.Infrastructure.Tests/Transport`,
  `/Serialization`, `/DependencyInjection`, `source/Percolator.Infrastructure.Windows.Tests`
- **Cards:** U, I, R (privacy clamp), T
- **Focus:** `KestrelPeerTransportServer.cs:101` `IServiceProvider` flag (pre-audit);
  `UnauthenticatedDeliveryEndpoint.cs:848` loop; Kestrel inner-host limits vs
  `DEC-RELAY-INNER-WEBHOST-KESTREL`/`TransportLimits` VO; pre-auth blinded limiter +
  cost-bucket member limiter vs `SYS-PRE-CRYPTO-INGRESS-PROTECTION` two-tier model
  (no raw-IP retention); hashed delivery tokens / pinned IK on capability rows /
  swarm `SHA-256(peer_key)` slots vs `DEP-INFRA-RELAY-DRAIN-TOKEN-DIGEST`;
  `AddPrivacyClampedLogging` actually floors `Percolator.*` at `Warning`
  (`INV-RELAY-PRIVACY-CLAMP`); `AuthenticatedRelayEndpoint.cs` (churn 6).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-4 — Group fanout, outbox & sender-key sealing; chat domain/app paths (77 files)

- **Status:** pending
- **Scope:** `source/Percolator.Apps.Chat/Features/{Messaging,Groups}` (+ remainder not in
  SL-5), `source/Percolator.Apps.Chat.Tests` (non-media), `source/Percolator.Application/Ports`,
  `/Services`, `source/Percolator.Application.Tests` (non-Hosting), `source/Percolator.Domain*`,
  `source/Percolator.PluginSdk`
- **Cards:** U, A, C, T
- **Focus:** `eec8e237` MRM fanout sealed only to distributed sender-key recipients;
  `ee33e892` outbox defer bounded to viable pairwise deliveries — verify the viability
  predicate can't silently drop the last viable recipient (outbox durability r11,
  `SYS-ATOMIC-STATE-PERSISTENCE`); encrypted avatar/description domain+ledger wiring
  (`f4b6e7bf`/`7ce76fb5`) vs `INV-PLAINTEXT-ZEROIZATION`/`INV-AGGREGATE-ENCAPSULATION`;
  read-receipt/timer events vs `INV-APP-EVENT-BUS-DECOUPLING`; receive-time ordering +
  composite cursor pagination.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-5 — Media pipeline & group profile sanitizers (13 files)

- **Status:** pending
- **Scope:** `source/Percolator.Apps.Chat/Features/Media`,
  `source/Percolator.Apps.Chat/Features/Groups/AvatarImageSanitizer.cs`,
  media/sanitizer tests + test doubles in `source/Percolator.Apps.Chat.Tests`
- **Cards:** U, M, T
- **Focus:** `RelayedAttachmentUploadService.cs:179` `staged = new MemoryStream()` vs
  O(1) streaming (`SYS-STREAM-AEAD-CHUNKED-TRANSFER`); `AvatarImageSanitizer.cs:200`
  `while (true)` bound; sanitizer can never be bypassed on an outbound path
  (`HAZ-PAYLOAD-METADATA-EXPOSURE`); `DEC-GENESIS-BLOB-TENANCY` honored by
  `2cb88a62`'s channel-existence bypass.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-6 — Desktop chat UX: transcript, bubble, composer, emoji, sidebar/inspector (87 files)

- **Status:** pending
- **Scope:** `source/Percolator.Desktop`, `source/Percolator.Desktop.Tests`,
  `source/Percolator.Desktop.Generators`, `source/Percolator.SourceGenerators`
- **Cards:** U, D, T
- **Focus:** subscription marshaling (`R3-011`/`VM-017`) on every event consumed by
  `ChatViewModel`/`ChatComposerViewModel`/`ProfileInspectorViewModel`; anchoring `[R3-005]`;
  `ChatTranscriptView`/`ChatTranscriptScrollEngine` virtualization + scroll logic
  (churn 9) for correctness at edges (first message, pagination, resize);
  `ChatMessageBubble.axaml` (churn 9) vs VIEW/STYLE tokens; `ItemsRepeater` realization
  fixes (`13a529a5`, `3ec7e9e4`, `b51b0dbc`, `1aff8f3f`, `e304a34e`) — verify the theme/
  selector fixes are structural, not patched-over; `ChatComposerViewModelFactory`
  `IServiceProvider` seam vs `[VM-009]`; `dc29d673`-adjacent marshaling in
  `PersonaNodeFacade` consumers; `[VM-010]`/`[VM-011]` on the new test suites.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-7 — File-transfer channel-relay coordination (17 files)

- **Status:** pending
- **Scope:** `source/Percolator.Apps.FileTransfer*`,
  `source/Percolator.Infrastructure/Plugins/FileTransfer`,
  `source/Percolator.Infrastructure.Tests/Plugins/FileTransfer`
- **Cards:** U, F, I, T
- **Focus:** `b614e138` all relay coordination endpoints resolved from channel state
  (`INV-CHANNEL-AUTHORITATIVE-RELAY` — no peer-supplied endpoint accepted without consent,
  `SYS-UNTRUSTED-ENDPOINT-SSRF-DENIAL`); `520874d9` pre-announce resource/state leaks —
  announce-abandon path must not leak registrations/sockets
  (`INV-EPHEMERAL-SESSION-LISTENER`); `GrpcSwarmTrackerClient` hashing of ephemeral token
  store keys (`RH-401/402/210` claims) vs `DEC-PRIVACY-GATED-PEX`.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-8 — Simulator (13 files)

- **Status:** pending
- **Scope:** `source/Percolator.Simulator`, `source/Percolator.Simulator.Tests`
- **Cards:** U, Sim, T
- **Focus:** `SimulatorNotifying*Decorator` pair — decorators must not create side-channel
  state (rule 14) or bypass outbox (r11); `dc29d673` facade event marshaling — every
  facade→VM notification marshaled to UI thread; `NewGroupDialogViewModel` avatar/
  description flow parity; `PersonaInspector` tabs expose only local-observer data (r2).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-9 — Integration test harness & fixtures (25 files)

- **Status:** pending
- **Scope:** `source/Percolator.ApplicationIntegrationTests`, `source/Percolator.ContractsTests`
- **Cards:** U, T, R
- **Focus:** `TestRelayServer.cs` (churn 9) — DI mutations must be read-only/harness-only
  (rule 13); `52d2f2b1` shared Postgres fixture — port/credential isolation across
  parallel tests; pin-honoring secrets options (`5e94bd92`); `S6/S7` wire-driven pending
  lifecycle + full verb lifecycle on Postgres vs `INV-RELAY-PENDING-BOUND`/`ADMIN-CONFINEMENT`;
  magic-sleep flags in this slice's files; ctor `= null` defaults in
  `TestRelayServer`/`TestNetworkTopology` (rule 1).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-10 — Persistence schema, entities & repositories (43 files)

- **Status:** pending
- **Scope:** `source/Percolator.Infrastructure.Sqlite`, `source/Percolator.Infrastructure.Postgres`
  (excluding SL-2 pending-registration files), `source/Percolator.Infrastructure.Tests/Persistence`,
  `source/Percolator.InfrastructureTests`
- **Cards:** U, I, T
- **Focus:** Postgres migrations vs `INV-PG-RELAY-SCHEMA-PARITY` + squashed-migration
  decision (`DEC-PG-SQUASHED-INITIAL-MIGRATION`); encrypted avatar/description columns +
  entities vs `DEP-INFRA-RELAY-ROOT-SECRET-EXCLUSION` (ciphertext only, no keys) and
  `REPO-011` blob encoding; `SqlConversationListQueryService` aggregation pushed to SQL
  vs `[REPO-006]`/`[REPO-007]`; idempotent re-save `[REPO-010]` on new tables.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-11 — Spec register diffs (4 files)

- **Status:** pending
- **Scope:** `source/SystemRequirements.md`, `source/RiskRegister.md`,
  `source/DecisionRegister.md`, `source/Percolator.Infrastructure/Requirements.md`
- **Cards:** Q
- **Focus:** new/changed entries keep the 3-tier symbol rule (no code symbols in `SYS-*`);
  `RH-*` hardening items cited by commit subjects (RH-001/003/004/201/203/206/210/401/402/601)
  trace to real register entries; new hazards carry `[Verify:]`/`[Control:]` and
  risk-benefit dispositions.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

---

## Closer Look shortlist (final deliverable)

- _pending Stage 2_
