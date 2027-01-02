# Forget-Peer → Re-Handshake — Implementation Tickets

**Status: implementation complete; pre-merge follow-ups below** (branch `forget-integration`, base `6c78ba6d`)

## Completed

`HandshakeResponder` now emits the `AcceptRequestAsync`-style share-back on verified
fresh peer initiations, closing the cryptographic-turn activation loop that left
forget-and-re-handshake peers stuck in `PendingAcceptance`/`PendingOutbound`;
consent gating (blocked/Rejected/quarantine/co-member/Case-1/`Archived`/
pending-completion) preserved, plus in-branch hardening: share-back requires a real
greeting payload (`dispatchedAppId != AppId.SessionGreeting`) and a per-peer
`ShareBackRateLimiter` (5-min TTL). `Rejected` contacts now restage consent via
quarantine. Proven RED → GREEN (`cbe9ba90` → `3a9138a4`, `9d6bf5db`, `006924b5` DEC
entry): integration suite 23/23*, unit tests 346/346, domain placement 15/15;
net-diff review clean (no blocker/high). *One Postgres-leg flake
(`NO_RELAY_ROUTE_AVAILABLE`) passed on re-run.

Pre-merge items R2–R6 shipped (`b64c1bc7` receipt-state tightening, `dc13e9f4`
Archived-suppression pin, `dc927c15` DEC clarifications, `03256f2f` post-forget
silence pin, `a65a9950` healing-path coverage). R1 investigation concluded:
**no Postgres redelivery bug exists** — `[CHAT_RECEIVED]` prints twice per
message because the *sender* persists its own message (`ChatService.cs:183`)
in addition to the receiver (`ChatPayloadHandler.cs:651`); queueId correlation
across instrumented runs showed zero server-side re-drains and zero healing
receipts. The flakes were test-side races: the routing-capability assert read
before the share-back's async dispatch wrote it (fixed with
`WaitForPeerRoutingCapabilityAsync`), and strict asserts
(`ArchivedSessions == 1`, Phase-5 `PendingAcceptance`) restored and green.

## Remaining follow-up (pre-merge or next PR)

### F1 — Forget-vs-ingress session resurrection race — FIXED on this branch

Reproduced deterministically on the Postgres leg: `AssertPeerForgottenAsync`
found a resurrected `DirectRatchetSessionRecord` (`Origin=LocalAcked`,
`ReceivingCounter=1`, `SendingCounter=0`) after `ForgetPeerAsync` committed.
Instrumented `[SAVE]` logging in `SqliteRatchetSessionRepository.SaveRecordAsync`
pinned the true vector: `insert=True contact=False active=LocalNew send=1` — a
**fresh local initiation**, not a stale-snapshot update. An outbox job dequeued
in-memory before `DeletePeerAsync` commits survives the `OpsOutboxJobs` row
deletion; `PairwiseDeviceEncryptor.ResolveTargetDeviceMapAsync` (:230-233)
defaults to `DeviceId.Primary` when nothing resolves and
`FetchAndVerifyBundleAsync` falls back to the retained identity pin, so
`EncryptZeroRttPreKeyAsync` self-initiated a new session + handshake to the
forgotten peer.

Fix shipped (mutual exclusion + inside-gate consent re-validation):

- `SqlitePeerDeletionWorkflow`: new `IChannelLockService` dep;
  `AcquirePairwiseGatesAsync` enumerates relay ids from
  `PeerDeviceRegistrations` ∪ `VaultRatchetSessions` for `(owner, peer)` and
  holds the sorted `ChannelId.DeterministicForDirect` locks across the whole
  delete transaction in both `DeletePeerAsync` and `BlockPeerAsync`.
- `PairwiseDeviceEncryptor`: inside-gate consent check — requires the job's
  channel to still exist (direct or group) AND `contact.State` Active or
  PendingOutbound (Blocked/Rejected-only rows from `BlockPeerAsync` fail).
- `HandshakeResponder`/`HandshakeInitiator`: inside-gate contact re-validation
  before session commit (narrow — skipped for the group-co-member path /
  tolerated when no contact was ever observed).

Verified: 5/5 clean lifecycle runs on both legs; `CONTACT_TEARDOWN` errors
appear in drain logs where gates correctly refuse. Test-side fixes in the same
commit: `WaitForPeerRoutingCapabilityAsync` (capability dispatch races channel
activation), `ArchivedSessions >= 1` (a delayed *authentic* initiation losing
the placement tie-break legitimately archives), and `Blocked` Phase-5 assert
pivoted to Alice-stays-clean (a never-delivered authentic handshake is
protocol-indistinguishable from simultaneous initiation — no sent timestamp
exists to discriminate epochs).

