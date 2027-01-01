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
(`NO_RELAY_ROUTE_AVAILABLE`) passed on re-run — same redelivery race tracked below.

## Pre-merge work (implement on this branch, in order)

### R1 — Postgres relay redelivery: investigate, fix, restore strict asserts (HIGH)

**Context:** mailbox is at-least-once **by design** — `IMailboxStreamSession`
doc: "server re-delivers unacknowledged envelopes; ack means durable local
receipt — never processed". The question is why acks didn't prevent duplicates.

**How redelivery works (verified):**
- Server: `AuthenticatedRelayEndpoint.cs` — stream open drains ALL unacked rows
  via `_capabilityStore.GetEnvelopesAsync` (:441); `sentQueueIds` HashSet dedupes
  live pushes only within that stream; ack handler → `AcknowledgeEnvelopeAsync`
  (:496); `DisplacementTrackingWriter` — a newer stream displaces the old, so
  unacked envelopes re-drain on the next stream open.
- Stores: `PostgresRelayMailboxCapabilityStore.cs:942`/`1003` and
  `SqliteRelayMailboxCapabilityStore.cs:922`/`983` — `GetEnvelopesAsync` is a
  plain `AsNoTracking` snapshot (no claim/lease/`FOR UPDATE SKIP LOCKED`), ack =
  `ExecuteDeleteAsync` by `(QueueId, RoutingToken)` — provider-identical, so a
  store-parity divergence is unlikely to be the root cause.
- Client: `MailboxDrainService.cs` live path is **spool → ack → process**:
  `_pendingStore.UpsertAsync` (:93, keyed by `QueueId`) → `AcknowledgeAsync`
  (:96) → `ProcessPersistedAsync` (:101). Re-delivered queueIds upsert the SAME
  spool record — **prime suspect: a post-process-delete redelivery re-inserts and
  re-dispatches** (no processed-tombstone). Also check `ProcessPersistedAsync`
  (:238-255) retained-for-retry semantics.
- A redelivered `PreKey` envelope **cannot** explain duplicate `[CHAT_RECEIVED]`:
  same `InitiatorBaseKey` → Case-1 → `DUPLICATE_MESSAGE` suppresses dispatch;
  fresh key → `TryRecordPreKeyHandshakeUsedAsync` → `HANDSHAKE_REPLAY_DETECTED`.
  Duplicate dispatch therefore requires either a distinct envelope (new
  ciphertext) or a re-dispatched spool record.

**Steps:**
1. Reproduce on the Postgres leg with `QueueId` logging in
   `MailboxDrainService`/`[CHAT_RECEIVED]`: same queueId twice → redelivery
   path; different queueIds → sender sent twice (check `OutboxWorker`
   retry/resend) or duplicate harness event subscription in `TestPersonaNode`.
2. Check spool dedupe: does `IPendingIngressStore.UpsertAsync` tombstone
   processed records or fully delete them (re-delivery → re-dispatch)?
3. Check ack-vs-reopen timing: `DrainScheduler`/`RelayMailboxDrainHost` stream
   lifetime vs `GrpcRelayMailboxClient.AcknowledgeAsync` (:179) — an ack
   arriving after a displaced/reopened stream re-drains.
4. Fix the confirmed cause.
5. **Restore strict asserts:** `bobRecord.ArchivedSessions.Should().HaveCount(1)`
   (~:57) and `bobBlockedChannelId` → `PendingAcceptance` (~:87) in
   `PeerForgetAndRehandshakeIntegrationTests.cs`.

### R2 — Receipt-emission contact-state tightening (HIGH, pre-existing leak)

`IsReceiptEmissionAuthorizedAsync` (`InboundIngressPipeline.cs:264`) returns
`true` for ANY non-null contact → `PendingApproval`/`Rejected` senders get
decryption-error receipts (liveness leak; Signal suppresses for unaccepted
message requests). **Decided:** authorize `Active` + `PendingOutbound` only;
`PendingApproval`/`Rejected` fall through to the existing shared-group check
(same boundary as the responder's co-member carve-out). `Blocked` is already
refused at :253.

```diff
         if (contact != null)
         {
-            return true;
+            return contact.State is ContactState.Active or ContactState.PendingOutbound;
         }
```

**Unit pin** (`AppHostPipelineTests`, has `FakeDecryptionErrorReceiptSender`):
PendingApproval contact sends an undecryptable `InboundDirectEnvelope` → assert
`_receiptSender.SendCount == 0`; add the `PendingOutbound`-authorized positive
case.

### R3 — Post-forget 1:1 silence pin (MED)

A-forgot-B ⇒ A has no contact/channel ⇒ `IsReceiptEmissionAuthorizedAsync`
returns `false` (no shared group) ⇒ B's message is dropped with **zero receipt**
(correct privacy behavior — no auto-heal with someone just forgotten).

- **Integration:** append to Phase 2 of the lifecycle test: Bob sends a message
  to Alice post-`AssertPeerForgottenAsync`; wait ~2s; assert Alice still has no
  contact, no session record, no pending handshake, no channel for Bob
  (reuse `AssertPeerForgottenAsync`).
- **Unit** (`AppHostPipelineTests`): undecryptable direct envelope from a
  no-contact sender → `SendCount == 0` + failure result.

### R4 — Authorized-healing coverage (MED, currently ZERO coverage)

`RecoverResendableSessionAsync` (`InboundIngressPipeline.cs:357-420`) has no
test. Unit-pin in `AppHostPipelineTests` (no `InboundIngressPipelineTests` file
exists — pipeline tests live there): drive `ProcessInboundAsync` with
`InboundDecryptionErrorReceiptEnvelope(ChannelId, recipientId=local,
senderId=peer, senderDeviceId, new DecryptionErrorReceipt(peerId, peerDeviceId,
tsMs, DecryptionErrorContentHint.Resendable), receivedAt)` from an **Active**
contact → assert session archived + `FakeRelayAnonymousPreKeyClient` fetch +
outbox re-initiation enqueued (bundle must pass pinned-key/signature validation —
reuse fixture bundle materials). Negative pins: `Blocked` contact receipt →
no-op (`:310`); `Implicit` hint on non-group channel → no-op (`:322`).

### R5 — `placement == Archived` share-back suppression unit test (MED)

`HandshakeServiceTests`: install Bob's `LocalNew` active session via
`_handshakeInitiator.InitiateHandshakeAsync` (:231 shows the call shape); loop
`BuildAliceEnvelope` (fresh ephemeral per call, ~50% tie-break odds) until
Alice's `SenderEphemeralKey` loses the lexicographic comparison vs Bob's active
`InitiatorBaseKey` (`DecidePeerInitiationPlacement` → `Archived`). Assert:
`SentPayloads` empty, `ActiveSession` still the `LocalNew` one, `ArchivedSessions`
grew by one.

### R6 — Doc clarifications (HYGIENE)

- `DEC-REHANDSHAKE-SHARE-BACK` (`Design.md`): append — *"A lost share-back leaves
  the initiator pending until either side next sends (outbound re-wraps as
  `PreKey` while `PendingPreKey` is unacknowledged, `MaxUnacknowledgedAge` = 30
  days re-initiates); the residual both-sides-silent stall is accepted — no
  retry beacon is emitted."* (**Decided:** accept, no retry machinery.)
- `DEC-GREETING-CONSENT-STAGING`: note the active-group-co-member carve-out also
  applies to `Rejected` contacts (a `Rejected` 1:1 decision doesn't revoke
  group-membership trust basis).
