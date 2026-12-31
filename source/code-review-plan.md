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
- [blocker|high] `path/to/file.cs:LINE` — why it matters (<SPEC-ID> or correctness|concurrency|security).
  Check: <the specific question a human must answer>
  Trigger: <caller + input that reaches it — required, proves reachability>
```

No per-slice summaries, no bookkeeping, no `medium`/`low` tier — anything that cannot
meet the severity rubric + trigger requirement is noise, not a finding.

## Review workflow — execute the `net-diff-code-review` skill

Process lives in `source/.agents/skills/net-diff-code-review/SKILL.md` — follow it
verbatim (Stage-1 high-bar scan → Stage-1.5 seam pass → Stage-2 fresh-verifier
disproof → shortlist). This plan is the **instance document**: it pins the range and
carries the repo-specific data the skill can't generate — dispositioned pre-audit
results, the capability/port deltas, and the slice table with tracking placeholders.

- **Range:** `git diff 4899f202d2c3fc4b756092c309c0d5198e20d599..238349f5`
- **Pre-audit script:** `source/.agents/skills/net-diff-code-review/scripts/preaudit.ps1
  -Base 4899f202...` — already run; results + triage notes are in § Mechanical
  pre-audit below (which also adds scans the script doesn't cover: `.ToList*`/
  sync-over-async, onion `using`-direction, log-template identifiers, `= null`
  defaults). Do not re-grep.
- **Invariant cards:** `source/.agents/skills/net-diff-code-review/references/cards/`
  — load per slice via its **Cards** column (U=universal, D=desktop, A=application,
  R=relay, C=chat, M=media, I=infra, F=file-transfer, T=tests, Sim=simulator, Q=qms).
  Open a full spec file only to confirm a suspected violation.
- **Seam contracts:** `source/.agents/skills/net-diff-code-review/references/seam-contracts.md`
  — all 5 apply to this range; contract 5 (spec↔reality) is SL-11's job.
- **Per-hunk history:** `git log -p --follow -- <file>` only when a net-diff hunk is
  suspicious and intent matters — never review commits wholesale.

## Excluded noise (pre-triaged — do not review)

- Deleted-at-HEAD docs: `Percolator.Relay/internet-hardening-tickets.md`,
  `Percolator.Relay/linux-relay.md`, `Percolator.ApplicationIntegrationTests/implementation-plan.md`
  (the three highest-churn files in the range; all gone).
- `.gitignore`, `.agents/skills/fluentassertions/.gitignore`, `source/Percolator.sln`
  (assembly adds only).
- All `*.md` plan/README/doc churn inside project dirs except the spec-register and
  `Design.md` files assigned to SL-11 and `Percolator.Relay/README.md` (SL-1c).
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

### materialization / sync-over-async / unbounded growth — perf

| Location @ HEAD | Triage |
|---|---|
| `Infrastructure.Sqlite/.../SqlChatMessageQueryService.cs:61,79` `.ToListAsync(ct)` | Page-bounded query result — verify the page cap exists and the query filters SQL-side first ([REPO-006]/[REPO-007]). |
| `Infrastructure.Sqlite/.../SqlGroupProfileQueryService.cs:45,50` `.ToListAsync` + `.ToList()` | Verify the second `.ToList()` operates on the already-materialized page, not a re-query. |
| `Desktop/.../ChatViewModel.cs:741` `_messagesList.Where(...).ToList()` + `538,604,608,611` | O(transcript) per event — acceptable only if transcript window is bounded (`ChatTranscriptScrollEngine` paging); verify no full-history scans on the reload path. |
| `Desktop/.../ChatComposerViewModel.cs:365,782`, `ChatMessageModel.cs:202-203`, `EmojiPickerViewModel.cs:106`, `EmojiCatalogService.cs:83,326`, `ChatComposer.axaml.cs:210`, `RelayedAttachmentBatchResult.cs:15,19` | Bounded UI/model snapshots — drop unless a caller passes unbounded input. |
| `Simulator/Program.cs:24` `.GetAwaiter().GetResult()` | Deliberate `[STAThread]` sync-over-async fix (`73d4d81a`) — dispositioned, do not flag. |
| `new ConcurrentDictionary` / `Channel.CreateUnbounded` in added production code | **Zero hits** — but the *pattern* matters: any cache/keyed dictionary added in this range must state its bound (cf. the unbounded-avatar-cache fix in the group-polish plan). Verify during slice scans. |

### other greps that came back clean

- `#pragma`, `TODO`/`HACK`/`FIXME`, in-code QMS tags (`Implements DEP-`, `Req:`): **zero hits** in added code.
- Onion `using`-direction: **zero** added `using` directives crossing inner→outer layer
  boundaries (Domain/Application/Apps adding Infrastructure, EF Core, Avalonia, gRPC,
  Npgsql). Do not re-scan; boundary violations, if any, are *semantic* — see
  § Architecture & capability delta.
- Identifier-bearing `Log{Trace|Debug|Information}` templates in added
  Relay/Infrastructure code: **zero hits** (`INV-RELAY-PRIVACY-CLAMP` holds at the diff
  level — verifier still confirms the floor is actually applied at composition).
- `= null` defaults: all hits are optional value parameters in test doubles / options
  records, not required-dependency evasion (rule 1 clear at diff level — still spot-check
  `TestRelayServer` / `TestNetworkTopology` ctor defaults during SL-9).
- Spec-register added lines: zero `SYS-*`/`DEP-*`/`HAZ-*` entries missing `[Verify:]`.
  **Correction:** `HAZ-*` entries do not carry `[Verify:]` (risk ratings, not
  verifications) — do not flag their absence; check `[Control:]` on SYS/DEP entries only.
- Generated-file noise excluded from review: `*.Designer.cs` migrations, `*.csproj`,
  `.sln`.

### high-churn files (touched by ≥4 commits — thrash/fragile-seam indicators)

`ChatMessageBubble.axaml` (9), `ChatTranscriptScrollEngineTests` (9), `TestRelayServer.cs` (9),
`ServeComposition.cs` (8), `AuthenticatedRelayEndpoint.cs` (6), `ChatViewModel.cs` (6),
`docker-compose.yml` (5), `Program.cs` (5), `Relay/Design.md` (5), `ServeEnvBinder.cs` (5),
`ChatTranscriptView.axaml(.cs)` (5), `TestDoubles.cs` (5). Deleted docs excluded (see § Excluded noise).
→ Prioritize these inside their slices; repeated rework signals a fragile seam.

## Architecture & capability delta (mechanical — already run)

### Port-surface delta (public members added on inward port interfaces)

Each addition is an under-spec candidate (must trace to `DEP-*`/`INV-*`/Design.md) AND an
interface-segregation candidate (`DEC-RELAY-SIGNING-KEY-PORT` precedent — narrow ports):

| Interface | New members | Owning slice / check |
|---|---|---|
| `Domain/Delivery/Ports/IPendingMailboxRegistrationRepository` | +1 | SL-2b/SL-10t: implemented in **both** Sqlite+Postgres? Covered by shared contract suite (`DEC-PG-CONTRACT-PARITY-VERIFICATION`)? |
| `Application/Hosting/IStunResponderPort` | +2 | SL-2a/SL-3a: justified by STUN adapter or fattened port? |
| `Application/Hosting/IRelayOpsSnapshot` | +1 | SL-2a/SL-1b: counter has a real `Interlocked` source (`DEC-RELAY-INMEMORY-ONLY-TELEMETRY`)? |
| `Application/Hosting/ILifecycleHandle` | +1 | SL-2a |
| `Application/Ports/IGroupWireCodec` | +2 | SL-4b: avatar/description codec members — placement vs `INV-PAYLOAD-OPACITY` |
| `Relay/Adapters/Hosting/IHostLifetimePort`, `IEnvVarSource` | +2/+1 | SL-1a/SL-1b |
| `Desktop/.../IChatComposerViewModelFactory`, `IEmojiCatalogService` | +1/+1 | SL-6b |

### New operator/config surface (under-spec trace target)

~30 new `PERCOLATOR_RELAY__*` env keys across families `LIMITS__*` (Kestrel bounds),
`POLICY__*` (quotas/TTL), `BLOBS__*`, `POSTGRES__*`, `SECRETS__*`, `MIGRATIONPOLICY`,
`FEATURES`, `BLOBROOT`. Each key must: (a) be bound by one of the six named binders
(`INV-RELAY-ENV-ONLY-CONFIG`), (b) fail closed when malformed, (c) appear in
`.env.example`/`Deploy/README.md` + `Percolator.Relay/Design.md` scope. A bound-but-
undocumented or undocumented-and-unbound key is a finding. Same treatment for the new
CLI verbs (`admin registrations <list|approve|reject|block>`,
`init`/`identity`/`migrate`/`healthcheck`) vs `INV-RELAY-COLDPATH-VERBS`.

### Semantic boundary checks (not greppable — do during slices)

- Port signatures must exchange domain VOs/aggregates only — never EF entities, wire
  DTOs, `DbContext`, `byte[]` where a VO exists (`INV-PURE-DOMAIN-PORTS`, `REPO-005`,
  `INV-DOMAIN-VALUE-TYPES`).
- Read models returned to Desktop must be flat DTOs from `*QueryService` — no domain
  aggregate or repository type reaches a ViewModel (`INV-CQRS-SEPARATION`, `VM-006`).
- New events: `IApplicationEvent` vs `IDomainEvent` boundary — application events publish
  post-commit from services, domain events drain from aggregates
  (`INV-APP-EVENT-BUS-DECOUPLING`); the new `ChannelMessagesReadEvent`/
  `ChannelDisappearingTimerChangedEvent`/`GroupAvatarChangedEvent`/`GroupDescriptionChangedEvent`
  must sit on the correct side.
- New `public` mutable members or public constructors on domain aggregates violate
  `INV-AGGREGATE-ENCAPSULATION`/`INV-INTERNAL-REHYDRATION` — check added aggregate code
  in SL-4a/SL-5 diffs.

## Seam contracts (Stage 1.5 — range-specific notes)

The 5 contracts are defined in the skill's `references/seam-contracts.md`. Range-specific
hooks for this diff:

- **Contract 1** (`TestRelayServer` ↔ `ServeComposition`): both churned 8–9× in this
  range — highest-drift-risk pair here. SL-9 × SL-1b.
- **Contract 2** (provider parity): `PendingMailboxRegistrationContractTests.cs` in
  `Percolator.Infrastructure.Postgres.Tests` is the shared-suite evidence — SL-10t.
- **Contract 3** (lifecycle ordering): `ServeCompositionTests` asserting step *order*
  is the enabler — SL-1d verifies it exists.
- **Contract 4** (migration↔entity): new encrypted avatar/description columns +
  `AddMailboxCapabilityIdentityKey` — SL-10.
- **Contract 5** (spec↔reality): register entries citing `RH-001` canonical ports,
  `RH-003/206` limiters, `RH-004/201/203/601` token hardening,
  `SYS-MEDIA-METADATA-SANITIZATION` — SL-11.

---


## Slices

Slices are capped ~15–25 **production** files each — sized so one pass can read every
hunk plus the ~50 lines of HEAD context Stage 2 requires. Test-only slices
(SL-1d, SL-3c, SL-4c, SL-6d, SL-9, SL-10t) get a **targeted Card-T pass**, not a
line-by-line audit: check `[VM-010]`/`[VM-011]` discipline, rules 13/14/15, and
whether new fakes/doubles model the real adapter's contract — nothing else.

Each slice: run `git diff 4899f202d2c3fc4b756092c309c0d5198e20d599..238349f5 -- <paths>`
(pathspecs are exact — no manual filtering needed). Stage-1 flags go under
**Candidates**, Stage-2 rejects under **Disproven**, survivors roll up to the shortlist.

### SL-1a — Relay secrets, env binding & domain VOs (19 files)

- **Status:** pending
- **Scope:** `source/Percolator.Relay/Adapters/Environment`,
  `source/Percolator.Relay/Adapters/Secrets`, `source/Percolator.Relay/Domain`
- **Cards:** U, R
- **Focus:** every new `PERCOLATOR_RELAY__*` key bound by a named binder + documented in
  `.env.example`/`Deploy/` + Design.md (capability delta — unbound or undocumented keys
  are findings); `SecretFileReader`/`RelaySecretGenerator` vs `INV-RELAY-SECRET-FILE-GATE`
  (mode bits `& 0o077`, exact-length reads, zeroize in `finally`, atomic 0400 writes,
  base64 whitespace tolerance, TOCTOU on paths); `INV-RELAY-ENV-ONLY-CONFIG` fail-closed;
  `TransportLimits` VO nullable-field=option-default semantics
  (`DEC-RELAY-TRANSPORTLIMITS-VO`); VOs self-validating (`INV-DOMAIN-VALUE-TYPES`).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-1b — Relay composition, verbs, lifecycle & ops (13 files)

- **Status:** pending
- **Scope:** `source/Percolator.Relay/Program.cs`, `source/Percolator.Relay/Composition`,
  `source/Percolator.Relay/Application`, `source/Percolator.Relay/Adapters/Cli`,
  `source/Percolator.Relay/Adapters/Hosting`
- **Cards:** U, R
- **Focus:** `ServeComposition.cs` (churn 8) vs `DEC-RELAY-PERVERB-ROOTS` +
  `INV-RELAY-ORDERED-LIFECYCLE` (feature gating at step inclusion, never inside a step)
  /`INV-RELAY-ADMIN-CONFINEMENT` (zero secrets/transport/hosted services on admin path);
  `Program.cs` dispatch + exit codes vs `DEC-RELAY-DISCRIMINATED-VERBS`/
  `INV-RELAY-COLDPATH-VERBS`/`INV-RELAY-IDENTITY-UNDERKEYS`; `RelayOpsSummaryLogger` vs
  `INV-RELAY-PRIVACY-CLAMP` + `DEC-RELAY-INMEMORY-ONLY-TELEMETRY` (pre-audit: its
  `Task.Delay` is `_timeProvider`-virtualized — compliant).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-1c — Relay deploy & container artifacts (13 files)

- **Status:** pending
- **Scope:** `source/Percolator.Relay/Dockerfile`, `source/Percolator.Relay/Deploy`,
  `source/Percolator.Relay/docker-compose.yml`, `source/Percolator.Relay/docker-compose.dev.yml`,
  `source/Percolator.Relay/.env.example`, `source/Percolator.Relay/.dockerignore`,
  `source/Percolator.Relay/Dockerfile.dockerignore`, `source/Percolator.Relay/.gitignore`,
  `source/Percolator.Relay/README.md`, `source/Percolator.Relay/Percolator.Relay.csproj`
- **Cards:** R, U
- **Focus:** `DEC-RELAY-PINNED-IMAGE-DIGESTS` (sha256 pins, self-contained `linux-x64`,
  non-root); `secrets-init` staging modes (Postgres TLS key `0600`); `e880c1be`
  auto-registration confined to `docker-compose.dev.yml`/`dev.env` only; **no `-w`**
  on these files — YAML indentation is semantics.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-1d — Relay host tests (23 files — targeted pass)

- **Status:** pending
- **Scope:** `source/Percolator.Relay.Tests`
- **Cards:** T
- **Focus:** Card T only — `SecretFileReaderTests` exercise real mode bits/temp files;
  `ServeCompositionTests` assert step ORDER (not just presence — enabler for seam
  contract 3); binder tests cover fail-closed paths (`CONFIG_MISSING`/`CONFIG_INVALID`).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-2a — Relay lifecycle engine & hosting steps (23 files)

- **Status:** pending
- **Scope:** `source/Percolator.Application/Hosting`,
  `source/Percolator.Application.Tests/Hosting`
- **Cards:** U, A, R, T
- **Focus:** `Percolator.Application.Hosting` step definitions vs
  `INV-RELAY-ORDERED-LIFECYCLE` fixed order (seam contract 3 — a step gated *inside*
  rather than at inclusion is a finding); `IStunResponderPort`/`IRelayOpsSnapshot`/
  `ILifecycleHandle` port additions (port-surface delta — segregation check);
  step tests assert order + fail-closed behavior, not just presence.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-2b — Pending-registration backlog, mailbox provisioning & blob staging (13 files)

- **Status:** pending
- **Scope:** `source/Percolator.Application/Delivery`,
  `source/Percolator.Infrastructure/Maintenance`,
  `source/Percolator.Infrastructure/Channels`,
  `source/Percolator.Infrastructure/Plugins/BlobStorage`,
  `source/Percolator.Infrastructure.Sqlite/Persistence/Repositories/SqlitePendingMailboxRegistrationRepository.cs`,
  `source/Percolator.Infrastructure.Postgres/Persistence/Repositories/PostgresPendingMailboxRegistrationRepository.cs`
- **Cards:** U, A, I, R (`INV-RELAY-PENDING-BOUND`)
- **Focus:** bounded backlog + TTL pruner vs `INV-RELAY-PENDING-BOUND` (latch semantics —
  `Approved`/`Rejected`/`Blocked` must survive sweeps; `requested_at_utc` immutable);
  `PostgresPendingMailboxRegistrationRepository.cs:80` `while (true)` loop;
  new `IPendingMailboxRegistrationRepository` member in both providers + shared
  contract suite (seam contract 2 — evidence lives in SL-10t); `OutboxWorker`/
  `RelayDirectoryService`/`NullRelayMailboxProvisioner` outbound staging honors
  outbox-first (r11); `ChannelRelayLookup`/`ChannelRelayResolver` resolve relay
  endpoints from channel state only (`INV-CHANNEL-AUTHORITATIVE-RELAY`);
  `LocalFileChunkStore`/`FileSystemBlobRootInitializer`/`BlobStagingOptions`
  `.percolator-part` vocabulary (`DEC-RELAY-PERCOLATOR-PART-STAGING`);
  `RelayPendingRegistrationsPrunedEvent` on the correct event-bus side.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-3a — Relay transport endpoints, server & wire contracts (19 files)

- **Status:** pending
- **Scope:** `source/Percolator.Infrastructure/Protos`,
  `source/Percolator.Infrastructure/Serialization`,
  `source/Percolator.Infrastructure/Transport/Endpoints`,
  `source/Percolator.Infrastructure/Transport/KestrelPeerTransportServer.cs`,
  `source/Percolator.Infrastructure/Transport/PeerTransportServerOptions.cs`,
  `source/Percolator.Infrastructure/Transport/PreAuthIngressInterceptor.cs`,
  `source/Percolator.Infrastructure/Transport/TransportDispatcher.cs`,
  `source/Percolator.Infrastructure/Transport/TransportCertificateSanBuilder.cs`,
  `source/Percolator.Infrastructure/Transport/InMemoryTransportCertificateProvider.cs`,
  `source/Percolator.Infrastructure/Transport/StunResponderAdapter.cs`,
  `source/Percolator.Infrastructure/Transport/UdpStunResponderService.cs`,
  `source/Percolator.Infrastructure/Transport/GrpcAnonymousGroupRelayClient.cs`,
  `source/Percolator.Infrastructure/Transport/GrpcRelayMailboxProvisioner.cs`
- **Cards:** U, I, R
- **Focus:** `KestrelPeerTransportServer.cs:101` `IServiceProvider` flag (pre-audit —
  forced by inner-`WebApplication` per `DEC-RELAY-INNER-WEBHOST-KESTREL`, or locator
  evasion?); `UnauthenticatedDeliveryEndpoint.cs:848` `while (true)` (verify it awaits
  the stream); pre-auth interceptor ordering **before** crypto/DB checkout
  (`SYS-PRE-CRYPTO-INGRESS-PROTECTION`); `AuthenticatedRelayEndpoint.cs` (churn 6) —
  registration PoP/identity-key pinning vs `DEC-ACCOUNT-IDENTITY-RANDOM-ACI`/
  `HAZ-RELAY-IDENTITY-SQUAT`; delivery-token digest verification
  (`DEP-INFRA-RELAY-DRAIN-TOKEN-DIGEST`, fixed-time + dummy-compare-on-miss);
  queued-envelope TTL always set + indexed (`DEP-INFRA-RELAY-ENVELOPE-TTL`);
  `ExchangeSwarmTrackerEndpoint`/`ExchangeTransferPipeEndpoint` opt-in + zero-disk
  (`SYS-FILETRANSFER-DIRECT-DATAPLANE-AND-DISCLOSURE`); `anonymous_group.proto`/
  `file_transfer_tracker.proto` field additions — new wire fields carry no sender
  identifiers or social-graph data (`SYS-BLINDED-RELAY-ENVELOPES`,
  `HAZ-RELAY-HEADER-CORRELATION`); `ProtobufGroupWireCodec`/
  `ProtobufGroupAvatarReferenceSerializer` round-trip fidelity for the new
  avatar/description members (`INV-PAYLOAD-OPACITY`).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-3b — Rate limiters, brokers, ops telemetry & secrets providers (15 files)

- **Status:** pending
- **Scope:** `source/Percolator.Infrastructure/Security`,
  `source/Percolator.Infrastructure/DependencyInjection`,
  `source/Percolator.Infrastructure/Transport/InMemory*.cs`,
  `source/Percolator.Infrastructure/Transport/RelayEndpointRateLimiters.cs`,
  `source/Percolator.Infrastructure/Transport/RelayOpsSnapshotProvider.cs`,
  `source/Percolator.Infrastructure/Transport/Relay/RelayEphemeralTokenStore.cs`
- **Cards:** U, I, R
- **Focus:** two-tier rate limiting — per-destination-account buckets on
  capability-gated endpoints, `HMAC(salt,IP)` blinded buckets pre-auth (never raw IP
  retention) (`SYS-PRE-CRYPTO-INGRESS-PROTECTION`/`DEC-SIGNAL-PARITY-RATE-LIMITING`);
  ephemeral token store hashed keys (RH-210); `RelayOpsSnapshotProvider` counters have
  real `Interlocked` sources only (`DEC-RELAY-INMEMORY-ONLY-TELEMETRY`);
  `Security/*` mounted-file providers vs `INV-RELAY-SECRET-FILE-GATE`;
  `AddPrivacyClampedLogging` actually floors `Percolator.*` at `Warning`
  (`INV-RELAY-PRIVACY-CLAMP`); InMemory* brokers are registered as the real production
  adapters here (single-process relay — legit) vs test-only use elsewhere (seam
  contract 2 checks they model real semantics).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-3c — Transport, security & serialization tests (23 files — targeted pass)

- **Status:** pending
- **Scope:** `source/Percolator.Infrastructure.Tests/Transport`,
  `source/Percolator.Infrastructure.Tests/Serialization`,
  `source/Percolator.Infrastructure.Tests/DependencyInjection`,
  `source/Percolator.Infrastructure.Windows.Tests`
- **Cards:** T
- **Focus:** Card T only — `LiveMailboxPushTests`/`WindowsPeerGrpcTofuRoundTripTests`
  real-socket waits are bounded physical events (rule-15 exclusion — verify bounds);
  rate-limiter tests assert blinded-bucket semantics not raw-IP storage; endpoint tests
  exercise real gRPC surfaces, no in-process mutation (rule 13).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-4a — Domain: delivery, group ledger & channel VOs (21 files)

- **Status:** pending
- **Scope:** `source/Percolator.Domain/Channels`, `source/Percolator.Domain/Delivery`,
  `source/Percolator.Domain.Kernel`, `source/Percolator.PluginSdk`
- **Cards:** U, A, C
- **Focus:** `eec8e237` MRM fanout seals only to distributed sender-key recipients —
  verify the seal set can't include undistributed/removed members
  (`HAZ-REMOVED-MEMBER-EAVESDROPPING`); `ee33e892` outbox defer bounded to viable
  pairwise deliveries — the viability predicate must not silently drop the last viable
  recipient (r11, `SYS-ATOMIC-STATE-PERSISTENCE`); encrypted avatar/description state on
  `GroupChannel`/`RelayGroupLedger` vs `INV-AGGREGATE-ENCAPSULATION` +
  `INV-PLAINTEXT-ZEROIZATION`; `RelayEndpoint` canonical 5100–5199 range
  (`DEC-CANONICAL-PORT-RANGE`); `ClientBearerSecret` zeroization
  (`INV-SECRET-ZEROIZATION`); new events on the correct `IApplicationEvent`/
  `IDomainEvent` side (semantic check, § capability delta).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-4b — Application & Apps.Chat services (22 files)

- **Status:** pending
- **Scope:** `source/Percolator.Application/Ports`, `source/Percolator.Application/Services`,
  `source/Percolator.Application/Groups`,
  `source/Percolator.Apps.Chat` `:(exclude)source/Percolator.Apps.Chat/Features/Media`
- **Cards:** U, A, C
- **Focus:** receive-time ordering + `MessagePageCursor` composite cursor — off-by-one/
  duplicate-row risk at page boundaries (correctness); read-receipt + timer events
  published post-commit via `IEventPublisher` (`INV-APP-EVENT-BUS-DECOUPLING`);
  `GroupLifecycleService` avatar/description wiring + `DEC-GENESIS-BLOB-TENANCY`
  (`2cb88a62`'s genesis bypass honors delegated tenancy exactly once);
  `ChatPayloadHandler` ingress auth (`INV-CHAT-SENDER-AUTH`); `IChatMessageQueryService`
  returns flat read models only (CQRS r8, `VM-006`); `GroupStateSynchronizer`
  fanout iterates joined/owned channels only (r4); `BlobStorageService`/
  `RelayEndpointFallback` real adapters, no fake returns.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-4c — Chat/domain/application tests (28 files — targeted pass)

- **Status:** pending
- **Scope:** `source/Percolator.Application.Tests` `:(exclude)source/Percolator.Application.Tests/Hosting`,
  `source/Percolator.Apps.Chat.Tests` `:(exclude)source/Percolator.Apps.Chat.Tests/Features/Media`
  `:(exclude)source/Percolator.Apps.Chat.Tests/Features/Groups/AvatarImageSanitizerTests.cs`
  `:(exclude)source/Percolator.Apps.Chat.Tests/TestDoubles/FakeGroupProfileDoubles.cs`
  `:(exclude)source/Percolator.Apps.Chat.Tests/TestDoubles/GroupLifecycleTestDoubles.cs`
  `:(exclude)source/Percolator.Apps.Chat.Tests/TestDoubles/RecordingBlobStorageService.cs`
  `:(exclude)source/Percolator.Apps.Chat.Tests/TestDoubles/TestImages.cs`,
  `source/Percolator.Domain.Tests`, `source/Percolator.Domain.IntegrationTests`
- **Cards:** T
- **Focus:** Card T only — `GroupChannelTests`/`RelayGroupLedgerTests` cover the
  sender-key recipient-exclusion and ledger-ordering matrix; new fakes
  (`FakeAnonymousGroupRelayClient`, `FakeBlobStorageService`,
  `InMemoryChannelRepository`) model the real ports' failure modes, not a friendlier
  fiction; outbox/drain tests assert at-least-once not best-effort.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-5 — Media pipeline & group profile sanitizers (14 files)

- **Status:** pending
- **Scope:** `source/Percolator.Apps.Chat/Features/Media`,
  `source/Percolator.Apps.Chat/Features/Groups/AvatarImageSanitizer.cs`,
  `source/Percolator.Apps.Chat.Tests/Features/Media`,
  `source/Percolator.Apps.Chat.Tests/Features/Groups/AvatarImageSanitizerTests.cs`,
  `source/Percolator.Apps.Chat.Tests/TestDoubles/FakeGroupProfileDoubles.cs`,
  `source/Percolator.Apps.Chat.Tests/TestDoubles/GroupLifecycleTestDoubles.cs`,
  `source/Percolator.Apps.Chat.Tests/TestDoubles/RecordingBlobStorageService.cs`,
  `source/Percolator.Apps.Chat.Tests/TestDoubles/TestImages.cs`
- **Cards:** U, M, T
- **Focus:** `RelayedAttachmentUploadService.cs:179` `staged = new MemoryStream()` vs
  O(1) streaming (`SYS-STREAM-AEAD-CHUNKED-TRANSFER`); `AvatarImageSanitizer.cs:200`
  `while (true)` bound; sanitizer can never be bypassed on an outbound path
  (`HAZ-PAYLOAD-METADATA-EXPOSURE`); `DEC-GENESIS-BLOB-TENANCY` honored by
  `2cb88a62`'s channel-existence bypass.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-6a — Transcript surface & scroll engine (17 files)

- **Status:** pending
- **Scope:** `source/Percolator.Desktop/Features/Chats/Controls/ChatTranscriptView.*`,
  `source/Percolator.Desktop/Features/Chats/Controls/ChatTranscriptScrollEngine.cs`,
  `source/Percolator.Desktop/Features/Chats/Controls/ChatTranscriptTemplateSelector.cs`,
  `source/Percolator.Desktop/Features/Chats/Controls/ChatMessageBubble.cs`,
  `source/Percolator.Desktop/Features/Chats/Controls/ReactionChip.cs`,
  `source/Percolator.Desktop/Features/Chats/Controls/ReactionPickerFlyout.*`,
  `source/Percolator.Desktop/Features/Chats/Themes/ChatMessageBubble.axaml`,
  `source/Percolator.Desktop/Features/Chats/ViewModels/ChatViewModel.cs`,
  `source/Percolator.Desktop/Features/Chats/ViewModels/ChatMessageViewModel.cs`,
  `source/Percolator.Desktop/Features/Chats/Models/ChatMessageModel.cs`,
  `source/Percolator.Desktop/Features/Chats/Models/ChatMessageAuxModels.cs`,
  `source/Percolator.Desktop/Features/Chats/Models/ChatMessageSnapshot.cs`,
  `source/Percolator.Desktop/Features/Chats/Models/TranscriptRows.cs`,
  `source/Percolator.Desktop/Features/Chats/Views/ChatView.*`
- **Cards:** U, D
- **Focus:** `ChatTranscriptScrollEngine` (churn 9) — virtualization correctness at
  edges (first message, pagination seam, resize, prepend vs append); the realization/
  selector fixes (`13a529a5`, `3ec7e9e4`, `b51b0dbc`, `1aff8f3f`, `e304a34e`,
  `50f0b514`) must be structural, not patched-over; `ChatViewModel` (churn 6)
  subscription marshaling `[R3-011]`/`[VM-017]` + anchoring `[R3-005]`; O(transcript)
  `.ToList()` sweeps at `ChatViewModel.cs:538,604,608,611,741` — bounded window only;
  `ChatMessageBubble.axaml` (churn 9) semantic tokens `[VIEW-004]`/`[STYLE-004..008]`.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-6b — Composer, emoji & attachment staging (15 files)

- **Status:** pending
- **Scope:** `source/Percolator.Desktop/Features/Chats/Controls/ChatComposer.*`,
  `source/Percolator.Desktop/Features/Chats/Controls/EmojiPickerFlyout.*`,
  `source/Percolator.Desktop/Features/Chats/ViewModels/ChatComposerViewModel.cs`,
  `source/Percolator.Desktop/Features/Chats/ViewModels/EmojiPickerViewModel.cs`,
  `source/Percolator.Desktop/Features/Chats/ViewModels/ComposerEnterDecider.cs`,
  `source/Percolator.Desktop/Features/Chats/Services/ChatComposerViewModelFactory.cs`,
  `source/Percolator.Desktop/Features/Chats/Services/IChatComposerViewModelFactory.cs`,
  `source/Percolator.Desktop/Features/Chats/Services/EmojiCatalogService.cs`,
  `source/Percolator.Desktop/Features/Chats/Services/IEmojiCatalogService.cs`,
  `source/Percolator.Desktop/Features/Chats/Services/NerdGlyphCatalogData.cs`,
  `source/Percolator.Desktop/Features/Chats/Models/ComposerMode.cs`,
  `source/Percolator.Desktop/Features/Chats/Models/EmojiPickerItemModel.cs`,
  `source/Percolator.Desktop/Assets/Data/emoji-catalog.json`
- **Cards:** U, D
- **Focus:** `ChatComposerViewModelFactory` `IServiceProvider` field vs `[VM-009]` —
  is the seam truly confined + documented (pre-audit flagged the comment's claim);
  per-channel composer lifecycle (dispose on channel close — `UISS-007`/`[R3-005]`);
  `ComposerEnterDecider` edge cases (IME, newline modifiers, empty draft);
  `EmojiCatalogService` static catalog — one-shot load, no per-keystroke reparse;
  attachment staging paths `ChatComposerViewModel.cs:365,782` bounded by picker input.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-6c — Sidebar, inspector, shell & session plumbing (26 files)

- **Status:** pending
- **Scope:** `source/Percolator.Desktop/Features/Chats/ViewModels/ChatsSidebarViewModel.cs`,
  `source/Percolator.Desktop/Features/Chats/ViewModels/GroupCreationDialogViewModel.cs`,
  `source/Percolator.Desktop/Features/Chats/Views/ChatsSidebarView.axaml`,
  `source/Percolator.Desktop/Features/Chats/Views/GroupCreationDialog.axaml`,
  `source/Percolator.Desktop/Features/Chats/Services/ConversationStateService.cs`,
  `source/Percolator.Desktop/Features/Chats/Services/ChatReloadCoordinator.cs`,
  `source/Percolator.Desktop/Features/Chats/Services/SessionScopeFactory.cs`,
  `source/Percolator.Desktop/Features/Chats/Services/ISessionScopeFactory.cs`,
  `source/Percolator.Desktop/Features/Chats/Models/ConversationSummaryModel.cs`,
  `source/Percolator.Desktop/Features/Chats/Models/GroupCreationModels.cs`,
  `source/Percolator.Desktop/Features/Inspector`,
  `source/Percolator.Desktop/Features/Shell`, `source/Percolator.Desktop/App.axaml`,
  `source/Percolator.Desktop/Common`, `source/Percolator.Desktop/Percolator.Desktop.csproj`
- **Cards:** U, D
- **Focus:** `ConversationStateService`/`ChatReloadCoordinator` vs `[UISS-002..007]` —
  off-UI fetch + on-UI commit under `_lock`, out-of-lock publication, persona teardown;
  `238349f5` peer-row dedup in `GroupCreationDialogViewModel`; `2cb88a62` genesis-avatar
  path surface (bypass is genesis-only); `ProfileInspectorViewModel` event marshaling +
  `LoadDownscaledPngBytes` Avalonia-type-in-VM (`VM-002` — was it excised or still
  present?); session-scope eviction on conversation close; `App.axaml` theme single
  provider `[STYLE-003]`; converters are genuinely multi-use `[VM-015]`.
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-6d — Desktop tests & generators (29 files — targeted pass)

- **Status:** pending
- **Scope:** `source/Percolator.Desktop.Tests`, `source/Percolator.Desktop.Generators`,
  `source/Percolator.SourceGenerators`
- **Cards:** T, D
- **Focus:** Card T only — `ChatTranscriptScrollEngineTests` (churn 9) assert scroll
  *contract* not pixel internals; `ChatViewModel*Tests` `IServiceProvider` fields must
  not mask a missing factory (`VM-009`); headless vs in-memory runner split `[VM-012]`;
  zero `Received(N)`/`HaveCount(N)` `[VM-010]`/`[VM-011]`; generator changes stay
  output-compatible with `[VM-018]` contracts.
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

### SL-9 — Integration test harness & fixtures (25 files — test code, harness-contract pass)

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

### SL-10 — Persistence schema, entities & repositories (25 files)

- **Status:** pending
- **Scope:** `source/Percolator.Infrastructure.Sqlite`
  `:(exclude)source/Percolator.Infrastructure.Sqlite/Persistence/Repositories/SqlitePendingMailboxRegistrationRepository.cs`,
  `source/Percolator.Infrastructure.Postgres`
  `:(exclude)source/Percolator.Infrastructure.Postgres/Persistence/Repositories/PostgresPendingMailboxRegistrationRepository.cs`
- **Cards:** U, I
- **Focus:** Postgres migrations vs `INV-PG-RELAY-SCHEMA-PARITY` + squashed-migration
  decision (`DEC-PG-SQUASHED-INITIAL-MIGRATION`); encrypted avatar/description columns +
  entities vs `DEP-INFRA-RELAY-ROOT-SECRET-EXCLUSION` (ciphertext only, no keys) and
  `REPO-011` blob encoding; `SqlConversationListQueryService` aggregation pushed to SQL
  vs `[REPO-006]`/`[REPO-007]`; idempotent re-save `[REPO-010]` on new tables;
  `AddMailboxCapabilityIdentityKey` migration enforces the first-claim identity-key pin
  (`DEC-ACCOUNT-IDENTITY-RANDOM-ACI`).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-10t — Persistence tests (19 files — targeted pass)

- **Status:** pending
- **Scope:** `source/Percolator.Infrastructure.Tests/Persistence`,
  `source/Percolator.Infrastructure.Tests/Plugins/Chat`,
  `source/Percolator.Infrastructure.Tests/Plugins/BlobStorage`,
  `source/Percolator.Infrastructure.Postgres.Tests`
- **Cards:** T, I
- **Focus:** Card T only — `Postgres.Tests/Contracts/PendingMailboxRegistrationContractTests`
  is the seam-contract-2 evidence that both providers satisfy the new port member
  (`DEC-PG-CONTRACT-PARITY-VERIFICATION`); `PooledRelayDbContextFactoryTests` uses a
  real factory, not a captive scope (r16/`[REPO-001]`);
  `SqlChatMessageQueryServiceTests.cs:182` `while (true)` poll has a real timeout;
  blob-root sweep tests assert `.percolator-part` vocabulary only
  (`DEC-RELAY-PERCOLATOR-PART-STAGING`).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

### SL-11 — Spec register & Design doc diffs (7 files)

- **Status:** pending
- **Scope:** `source/SystemRequirements.md`, `source/RiskRegister.md`,
  `source/DecisionRegister.md`, `source/Percolator.Infrastructure/Requirements.md`,
  `source/Percolator.Application/Design.md`,
  `source/Percolator.Apps.FileTransfer/Design.md`, `source/Percolator.Relay/Design.md`
- **Cards:** Q
- **Focus:** new/changed entries keep the 3-tier symbol rule (no code symbols in `SYS-*`);
  `RH-*` hardening items cited by commit subjects (RH-001/003/004/201/203/206/210/401/402/601)
  trace to real register entries; `SYS-*`/`DEP-*` additions carry `[Verify:]`/`[Control:]`;
  new hazards carry risk ratings + dispositions (hazards don't carry `[Verify:]`);
  every capability in § Architecture & capability delta traces to a register/Design line;
  spec claims match HEAD behavior (seam contract 5).
- **Candidates:** _none yet_
- **Disproven:** _none yet_

---

## Closer Look shortlist (final deliverable)

- _pending Stage 2_
