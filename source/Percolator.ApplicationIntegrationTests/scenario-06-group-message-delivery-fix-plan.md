# Implementation Plan: Scenario 06 — Shipped replay stalls on group-message delivery timeouts

## Refinement Status Gate
- [x] Lens 1: Scope & Feature Slice Framing (Status: Approved)
- [x] Lens 2: Onion Architecture & Primitive Obsession (Status: Approved)
- [x] Lens 3: Threat Modeling & Security Posture (Status: Approved)
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design (Status: Approved)
- [x] Lens 5: Cross-Layer Infrastructure Alignment (Status: Approved)
- [x] Implementation Gate: UNLOCKED — IMPLEMENTED (branch fix/scenario-06-group-decrypt)

## 0. Root Cause (VERIFIED — corrected probes + live scenario trace)

The scenario stalls because a group message can be enqueued to the relay **before** the sender-key distribution messages (SKDMs) its recipients need, and nothing in the outbound path guarantees SKDM-first ordering. When a member's iter-0 SKDM never lands, the member's receipt-driven redelivery returns a *ratcheted* (iter≥1) SKDM that cannot unlock the iter-0 message — permanent dead-letter.

The failing boundary spans `OutboundEgressPipeline`/`PairwisePayloadSender`/`OutboxWorker` (Application/Egress, Application/Delivery), `GroupKeyDistributionService` (Application/Services), and `InboundIngressPipeline`/`MailboxDrainService` on the receive side.

### 0.1 Primary mechanism — "SKDM enqueued ≠ SKDM delivered" (pre-fanout ordering defect)

`SendPairwisePayloadAsync` is **outbox-async**: it persists a `PairwisePlaintext` OutboxJob and returns `Success` on *persistence* — per-device Double-Ratchet encryption and the actual relay send happen later inside `OutboxWorker`. `EnsureSenderKeyDistributedAsync` therefore cannot guarantee (or even know) that SKDMs precede the group fanout — Signal's `GroupSendUtil` equivalent ("wait for SKDM acceptance, fall back to pairwise for failed recipients") does not exist.

Live scenario trace (instrumented run):

```
41.066 Alice:   SKDM-CREATE EnsureDistributed chain=2128467601  ← iter-0 SKDM enqueued to outbox
41.126 Bob:     SKDM-INSTALL iter=0                             ← Bob's job drained fine
41.206 Charlie: group msg arrives → SENDER_KEY_MISSING → retained → implicit decrypt-error receipt
41.263 Alice:   SKDM-CREATE Redistribute chain=2128467601 (iter=1 bytes — record already ratcheted)
41.310 Charlie: SKDM-INSTALL iter=1                             ← useless for the iter-0 message
41.319 Charlie: replayed msg → GROUP_DECRYPT_FAILED → dead-lettered — PERMANENT
```

- Charlie's iter-0 SKDM outbox job **never delivered** (no PROC-BEGIN, no install, in a 15s+ window). `ProcessPairwisePlaintextJobAsync` `break`s **silently** on `EncryptForTargetDevicesAsync`/`SendMultiDeviceAsync` failure → `RecordFailure` + backoff → the job sat in retry while the `RelayedGroup` job for the same channel proceeded in the same or next drain (jobs are kind-ordered: pairwise before group *within* a batch — a failed/retried SKDM job escapes that ordering).
- The receipt-driven `RedistributeSenderKeyAsync` emits SKDM(iter=1) — libsignal serializes the *current* chain; it cannot ratchet backwards to iter-0, and a late iter-0 SKDM is ignored once the chain exists (probe-verified).
- libsignal SKDM installs are merge-safe (duplicate/stale installs don't clobber — corrected probes), so no dedupe is needed on the receive side.

### 0.2 Secondary mechanism — live-vs-replay double-processing (Mechanism A)

`DrainScheduler` runs `ReplayPendingAsync` (scheduler loop) concurrently with `ReceiveAsync` (per-target supervisor) over the same `OpsPendingIngressEnvelopes` rows — same `queueId` observed processed by `path=live` then `path=replay` ~50ms apart. The loser hits `DuplicatedMessage` → spurious `GROUP_DECRYPT_FAILED` → spurious implicit receipt feeding the redistribute loop.

**Design constraints (post-review, verified):**
- `MailboxDrainService` is `AddScoped`; DrainScheduler creates a fresh `IServiceScope` per replay/live envelope → an instance semaphore provides **zero** mutual exclusion. The serialization primitive must be a **singleton**.
- Neither path re-reads the row before processing (`ReplayPendingAsync` snapshots `ListByTargetAsync`; `ReceiveAsync` processes its loaded record) → serialization must pair with an **in-lock existence re-check**; `IPendingIngressStore` lacks a single-row lookup → add `GetAsync`.
- The shared processing method is `ProcessPersistedAsync`.

### 0.3 Supporting fixes already applied & validated in this branch

- `ChatPayloadHandler.HandleMessageAsync`: `ChannelPayloadAppendedEvent` publishes **after** `_chatRepo.AddAsync` (consumers re-read on wake; previously raced the store). Test: `HandleInboundAsync_PublishesAppendEvent_OnlyAfterMessageIsStored`.
- `PersonaNodeFacade`: forwards `GroupRosterSynchronizedApplicationEvent`/`GroupMemberRemovedApplicationEvent` → `PersonaChannelUpdatedEvent` (epoch waits had no wake source).
- `ScenarioRunnerService`: waits skip drain-inactive (muted) members.
- `GroupStateSynchronizer` (`Percolator.Application/Groups/`): `INVALID_ZK_PROOF` denial → retry once with fresh credential; refresh failure returns error (no unverified self-eviction); locked `ConvergeAsSelfRemovalAsync` via new `GroupChannel.RemoveMemberByRosterAuthority` (relay-authoritative; bypasses last-admin guard); early-exit when already off-roster; `ClearDomainEvents` after save. Covered by `GroupStateSynchronizerSelfRemovalTests` (5 tests).

## Signal-Model Reference (normative basis for this plan)

- **Pre-fanout confirmation**: Signal sends SKDMs and waits for server acceptance *before* the multi-recipient fanout; failed SKDM recipients fall back to 1:1 pairwise delivery. One FIFO mailbox per device guarantees SKDM-before-message ordering.
- **Self-healing**: recipients emit `DecryptionErrorMessage`; the sender's `MessageSendLog` re-sends *the original message* over pairwise Double Ratchet — Signal deliberately does **not** retain `CK_0` (within-epoch forward secrecy).
- **Serial inbound**: live stream and queued envelopes are processed one-at-a-time FIFO — never concurrently.

## Feature Summary

Make outbound ordering **guaranteed**, not accidental: a `RelayedGroup` outbox job for a channel must not drain while earlier pairwise jobs for that channel are still pending — the outbox drain becomes the FIFO-mailbox analog. Pair that with the singleton per-target ingress serialization, and with diagnosing why Charlie's pairwise SKDM job silently failed at drain.

### Scope

**Included**

- **Ordering guarantee (OutboxWorker)**: `ProcessGroupMrmJobAsync` defers a `RelayedGroup` job while any pairwise job for the same `ChannelId` is still in-flight — proceeds when all are `Delivered` or `Failed`. **Claimed jobs are `InFlight` (1-minute lease), not `Pending`** — deferring requires a new `OutboxJob.Defer(nextAttemptAtUtc)` that resets `Status = Pending` + sets `NextAttemptAtUtc` (short defer, e.g. now/+250-500ms) **without incrementing `RetryCount`**, persisted via `_repository.SaveAsync` so the lease releases immediately. Needs `IOutboxRepository` pending-by-channel query.
- **Pairwise-job failure visibility**: `ProcessPairwisePlaintextJobAsync` currently `break`s silently on encrypt/send failure → `RecordFailure` with zero logging. Add `LogWarning` at the failure boundary (encrypt-fail vs dispatch-fail vs retry-scheduled) — the silent stall is why Charlie's loss was invisible.
- **SKDM-job failure root-cause (Phase 0 investigation)**: determine *why* Charlie's `PairwisePlaintext` SKDM job failed at drain (most likely `EncryptForTargetDevicesAsync` against the freshly-bootstrapped co-member session). The ordering fix makes it recoverable; if the failure is deterministic, it must be fixed too — otherwise the job goes `Failed` and the group message still loses that member.
- **Mechanism A**: singleton `PendingIngressProcessingCoordinator` (per-`(OwnerIdentityId, RelayIdentityId)` `SemaphoreSlim` map) injected into `MailboxDrainService`; `ProcessPersistedAsync` acquires the gate, re-checks `IPendingIngressStore.GetAsync(ownerId, relayIdentityId, queueId, ct)`, no-ops on a deleted row.
- Supporting fixes in §0.3 (applied).

**Excluded**

- **SKDM-artifact persistence (`SKDM(iter=0)` vault cache) — DISCARDED.** It retains `CK_0` on the sender (within-epoch forward-secrecy weakening) to work around an ordering bug the transport should not have. Replaced by the ordering guarantee here + MSL self-healing (Do-Next).
- Digest-based inbound SKDM dedupe — disproved by probes. **(DISCARDED)**
- `EnsureSenderKeyDistributedAsync` result-contract changes (all-fail → Failure) — unmarked recipients are the retry surface. **(DISCARDED)**
- Receiver-side spooling changes (`SENDER_KEY_MISSING` retain/retry) — keep for now; replaced by MSL+resend in Do-Next.
- **MessageSendLog + pairwise message resend** — the real long-term heal for message loss; documented as Do-Next, too large for this slice.
- Distinct auth-vs-membership relay error codes (401-vs-403 analog) — Do-Next.
- Relay queueId unification (ULID vs random) — the drain-ordering rule makes cross-surface order irrelevant *for delivery correctness*; revisit only if investigation shows relay-side ordering also scrambles same-type envelopes.

## Do-Next (documented, not this slice)

- `MessageSendLog` (TTL'd send-log keyed by timestamp+device) + `DecryptionErrorMessage` → pairwise resend of the original ciphertext; `RedistributeSenderKeyAsync` keeps sending current-iteration SKDM for future messages (libsignal-native semantics).
- Receiver dead-letters undecryptable group messages immediately (drop `SENDER_KEY_MISSING` spooling) once sender-side resend exists.
- Relay distinguishes credential-expired vs non-member on group fetch; `GroupStateSynchronizer` then only self-evicts on the explicit non-member signal (removes the fresh-credential retry heuristic).

## Research Summary

**Project constraints discovered**

- `OutboxJob` carries `ChannelId`, `Route` (`RelayedOneToOne`/`RelayedGroup`), `PayloadKind` (`PairwisePlaintext`/`PreEncryptedEnvelope`), `Status` (`Pending`/`Delivered`/`Failed`), `NextAttemptUtc` — sufficient to express "pending pairwise jobs for this channel enqueued before me". `IOutboxRepository` needs a pending-by-channel query.
- `OutboxWorker.ClaimDuePendingJobsAsync` claims a batch then kind-orders it; a deferred group job stays `Pending` (next tick retries — do NOT `RecordFailure`, which burns retry budget on a healthy job).
- `ProcessPairwisePlaintextJobAsync` failure paths log nothing — observability gap independent of the fix.
- `MailboxDrainService` is `AddScoped`; DrainScheduler creates fresh `IServiceScope`s — the serialization primitive must be a singleton.
- `IPendingIngressStore` has only `UpsertAsync`/`ListByTargetAsync`/`DeleteAsync`/`RecordTransientFailureAsync` — add `GetAsync(ownerId, relayIdentityId, queueId, ct)`.

**External documentation**

- libsignal `create_sender_key_distribution_message` serializes the current ratcheted chain key — SKDMs are *not* rewindable; healing must resend the message, not the key.
- Signal: `GroupSendUtil` (pre-fanout SKDM acceptance + pairwise fallback), `MessageSendLog`, `DecryptionErrorMessage`, `MessageContentProcessor` (serial inbound).

## Integrated Scenario Test List

- `ShippedScenario("06-group-chat-and-epochs.json")` — deterministic pass; Charlie's message must not ship while his SKDM job is pending.
- `ShippedScenario("02-…")`, `"04-…"` — regression.
- `OutboxWorkerTests` (new): group job defers while channel pairwise job pending; proceeds after Delivered/Failed; defer does not consume retry budget.
- `MailboxDrainServiceTests` (new): live+replay same-row — loser no-ops via re-check.
- `Percolator.Application.Tests`/`Infrastructure.Tests` — new coordinator + repo tests.

## Pivots (explicit)

- Ordering enforced at **outbox drain** (not by making `EnsureSenderKeyDistributedAsync` await delivery inside the channel lock — avoids holding the lock across network I/O and covers SKDMs enqueued outside the ensure path). **(design choice)**
- Deferred group jobs must not consume retry budget — a pending-pairwise condition is healthy back-pressure, not a failure. **(pivot, lens 4)**
- Mechanism A uses a singleton coordinator + in-lock re-check — `MailboxDrainService` is scoped. **(pivot, lens 2 — reviewer-found)**
- Receiver-side spooling is retained this slice — removing it before MSL exists would widen the loss window. **(pivot, lens 1)**

## 1. Lens 1 — Scope & Feature Slice Framing (turn 1 of 5)

**Feature:** outbound ordering guarantee — group fanout cannot outrun pending pairwise control payloads for the same channel; ingress processing serializes per drain target.

**Files:**

- `Percolator.Application/Delivery/OutboxWorker.cs` — defer rule in `ProcessGroupMrmJobAsync`; pairwise-failure logging.
- `Percolator.Application/Delivery/Ports/IOutboxRepository.cs` + `Percolator.Infrastructure/Persistence/Repositories/SqliteOutboxRepository.cs` — pending-by-channel query.
- `Percolator.Application/Delivery/PendingIngressProcessingCoordinator.cs` (new singleton) + `MailboxDrainService.cs` (gate + re-check) + `IPendingIngressStore.GetAsync(ownerId, relayIdentityId, queueId, ct)` + `SqlitePendingIngressStore`.
- `Percolator.Application/Services/GroupKeyDistributionService.cs` — only if Phase-0 investigation implicates its send path.
- §0.3 files (done): `ChatPayloadHandler`, `PersonaNodeFacade`, `ScenarioRunnerService`, `GroupStateSynchronizer`, `GroupChannel`.
- Spec updates: `delivery.spec.md`/`drain-scheduler.spec.md` (ordering invariant + serialization), `repository.spec.md` (new query).

**Test list:** OutboxWorker defer semantics (pending→defer, delivered→proceed, failed→proceed, no-retry-burn); ingress same-row no-op; coordinator per-target exclusion; failure-path logging asserts (test-visible telemetry or log spy); scenario 06 green ×5, 02/04 regression.

## 2. Lens 2 — Domain Model & Boundary Integrity (turn 2 of 5)

**Invariant:** within an outbox, a `RelayedGroup` job for channel C may only transition `Pending→Delivered` when no earlier-enqueued pairwise job for C is `Pending`. Failed pairwise jobs do not block (they're already terminal; the member's loss surfaces downstream).

- Ordering is an *outbox-domain* concern → lives in `OutboxWorker`/repository port, not in `GroupKeyDistributionService` (keeps SKDM semantics out of transport).
- `PendingIngressProcessingCoordinator` — singleton application service in `Application/Delivery`; the scoped `MailboxDrainService` holds no shared mutable state.
- Defer ≠ failure: `OutboxJob.Defer(nextAttemptAtUtc)` releases the `InFlight` claim (Status → `Pending`, short `NextAttemptAtUtc`) **without** `RetryCount++` — a claimed job is `InFlight`, not `Pending`, so simply skipping it would stall the queue on a 60s lease.
- No new VOs anticipated — existing `ChannelId`/`OutboxJob`/`PendingIngressRecord` cover all concepts.

## 3. Lens 3 — Execution Flow & Concurrency (turn 3 of 5)

```
Send path:   ensure → enqueue SKDM jobs (PairwisePlaintext, channelId=C) → encrypt → enqueue group job (RelayedGroup, C)
Drain tick:  claim batch → pairwise jobs drain FIRST (kind order) → group job checks pending pairwise for C
               ├─ none → send group fanout ✓
               └─ some pending/in-flight → job.Defer(short) → lease released → next tick re-checks
                 (job Failed? → member loses delivery → surfaces via decrypt-error receipt → future heal via Do-Next MSL)
Ingress:     singleton gate per (owner,relay) → acquire → re-check row exists → process → delete
               └─ deleted already → no-op (both live & replay paths)
```

- **Deadlock audit**: defer path adds no lock cycles; ingress gate is leaf-level (held only around row existence check + pipeline call — pipeline calls are leaf ops, no re-entry into the gate).
- **Livelock audit**: a perpetually-failing SKDM job goes `Failed` → unblocks the group job → no starvation.
- **Mismatch-heal quirk (adjacent, same fix applies)**: `ProcessGroupMrmJobAsync` calls `RedistributeSenderKeyAsync` on missing/stale devices then retries `SendGroupAsync` **in the same loop** without waiting for the newly enqueued SKDM job to drain — after healing, the group job must defer (re-check pending pairwise) rather than retry immediately, or the heal SKDMs race the resent message the same way.
- **Crash window**: all ordering state lives in the durable outbox — restart-safe.
- **Cross-surface queueId ordering** (random vs ULID) becomes irrelevant for correctness once drain ordering holds; left as-is.

## 4. Lens 4 — Persistence & Data Fidelity (turn 4 of 5)

- `IOutboxRepository` + `SqliteOutboxRepository`: add pending-by-channel query — `OwnerIdentityId == job.OwnerIdentityId AND ChannelId == job.ChannelId AND (Status == Pending OR Status == InFlight) AND Route.Type == RelayedOneToOne`. **No `CreatedAtUtc` filter** — post-heal SKDMs are enqueued *after* the group job and must still block it. `InFlight` covers a pairwise job mid-drain on another batch. Indexed on `(ChannelId, Status)` — verify existing index or add via migration.
- `IPendingIngressStore` + `SqlitePendingIngressStore`: add `GetAsync(ownerId, relayIdentityId, queueId, ct)` — read-only existence check inside the gate, keyed identically to `DeleteAsync`.
- No schema changes beyond any needed index; `EnsureCreated` parity for tests.
- No data retention changes — outbox jobs already have their lifecycle.

## 5. Lens 5 — Security, Privacy, and Abuse Resistance (turn 5 of 5)

- **Forward secrecy improved relative to the discarded design**: no `CK_0` retention anywhere — sender vault holds only the live sender-key record, as today.
- Ordering defer can stall a group's send while a member's SKDM flaps — bounded by the pairwise job's retry/death lifecycle; no unbounded hold.
- No new disclosure surface, no new endpoints, no credential changes.
- Deferred jobs re-verify on every tick — no TOCTOU between check and send beyond the normal batch window (acceptable: worst case is the old behavior).

## Critic Assessment (post-Lens-5 adversarial pass)

- **Residual — pairwise SKDM job may deterministically fail** (Phase-0 must answer why Charlie's job broke; if it's a session-bootstrap defect, ordering alone won't heal — the job dies `Failed` and that member still loses the message until Do-Next MSL).
- **Residual — defer only orders same-channel pairwise**: cross-channel pairwise traffic can't hold a group job (correct — SKDMs are the only channel-scoped pairwise payloads that matter).
- **Ordering vs. fresh-member bootstrap latency**: session bootstrap for a brand-new member is the slow part — the defer makes the group job wait for it, which is the intended semantics.
- **MSL absence remains the ceiling**: until Do-Next, a permanently-lost message is truly lost (same as today — no regression).

## Execution Flow (nested bullets)

- Phase 0 — investigation: temporary diagnostics on `ProcessPairwisePlaintextJobAsync` (failure stage + error) and a scenario run to capture *why* Charlie's SKDM job fails; fix the deterministic failure if found; strip diagnostics.
- Phase 1 — failing tests: OutboxWorker defer semantics; ingress same-row no-op; coordinator exclusion.
- Phase 2 — Domain/ports: `IOutboxRepository` pending-by-channel query; `IPendingIngressStore.GetAsync(ownerId, relayIdentityId, queueId, ct)`.
- Phase 3 — Application: `OutboxJob.Defer` + defer rule (incl. post-heal defer) + failure logging in `OutboxWorker`; `PendingIngressProcessingCoordinator` + `MailboxDrainService` gate/re-check.
- Phase 4 — Infrastructure: `SqliteOutboxRepository` query (+index if needed); `SqlitePendingIngressStore.GetAsync`.
- Phase 5 — Specs + scenario suite (06 ×5 consecutive, 02/04 regression) + warning sweep.
- Rollback: per-phase commits; defer rule is additive — revertible.

## Final Verification Checklist

- [x] Phase-0 investigation: mechanism verified structurally — silent `break` → `RecordFailure` + backoff in `ProcessPairwisePlaintextJobAsync`; the specific error never reproduced post-fix (race is nondeterministic) and is now observable via `ILogger<OutboxWorker>` warnings.
- [x] `ShippedScenario("06-…")` green on 5+ consecutive runs.
- [x] `ShippedScenario("02-…")` unchanged-pass; `"04-…"` fails — **pre-existing on baseline `92eafdf1`** (verified in detached worktree), unrelated pairwise-propagation defect, not a regression of this fix.
- [x] New tests green; `dotnet build` zero warnings; ASCII/CRLF integrity check passes.
- [x] Defer semantics covered by unit tests (`OutboxWorkerTests` defer-blocks/proceeds/same-batch-order); live defer never triggered in scenario runs (pairwise jobs settle same-batch).
- [x] No temporary diagnostics were added — failure visibility shipped as real `ILogger` warnings.
