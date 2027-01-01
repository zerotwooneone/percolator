# Forget-Peer → Re-Handshake — Implementation Tickets

**Status: COMPLETE** (branch `forget-integration`, base `6c78ba6d`)

## Summary

`HandshakeResponder` now emits the same `IInitialHandshakePayloadProvider` share-back
that `AcceptRequestAsync` sends after approval, gated to verified fresh peer
initiations (new `InitiatorBaseKey`, `placement == Active`) on the live
direct-channel path — closing the initiator's cryptographic-turn activation loop
that previously left a forgetting-and-re-handshaking peer stuck in
`PendingAcceptance`/`PendingOutbound` forever. `Rejected` contacts now restage
consent via quarantine; share-back stays suppressed for `PendingApproval`/
`Rejected`/blocked senders, group-co-member-only envelopes, Case-1
retransmissions, `Archived` placements (simultaneous-initiation loss), and
`CompletePendingHandshakeAsync` (the approval ceremony owns that share-back).
Two review-found hardenings shipped in-branch: share-back fires only when the
initiation's inner payload is an actual greeting (`dispatchedAppId !=
AppId.SessionGreeting` — SessionGreeting initiations are healing re-initiations,
not reconnects, and share-backing them is a silent liveness oracle), and a
per-peer `ShareBackRateLimiter` (5-min TTL, `DecryptionErrorReceiptRateLimiter`
shape) bounds probing and account-level outbound fan-out.
Verified end-to-end by `PeerLifecycle_Forget_Rehandshake_Quarantine_Blocked_And_RejectRestage`
(RED → GREEN on both Sqlite and Postgres relay legs) plus unit pins in
`HandshakeServiceTests`.

## Commits

- `cbe9ba90` — failing repro (RED): harness helpers + lifecycle test
- `3a9138a4` — fix (GREEN): responder share-back + unit coverage
- `006924b5` — `DEC-REHANDSHAKE-SHARE-BACK` in `Percolator.Application/Design.md`

## Verification

`Percolator.ApplicationIntegrationTests` 23/23, `Percolator.Application.Tests`
344/344, `Percolator.Domain.Tests` placement 15/15. Net-diff review
(`net-diff-code-review`): no blocker/high; two Tier-3 follow-ups below.

## Pre-merge follow-ups (implement on this branch before merging to main)

### High priority

- ~~Silent liveness oracle~~ **DONE in-branch** — `dispatchedAppId != AppId.SessionGreeting` gate + `ShareBackRateLimiter` (see Summary).
- ~~Share-back amplification / no rate limit~~ **DONE in-branch** — same limiter bounds the N×D account-level fan-out.
- **Postgres relay redelivery is likely a real bug, not benign at-least-once:**
  `[CHAT_RECEIVED]` printed twice per message. A redelivered `PreKey` envelope
  **cannot** explain it — same `InitiatorBaseKey` → Case-1 → `DUPLICATE_MESSAGE`
  suppresses dispatch; a fresh key → `TryRecordPreKeyHandshakeUsedAsync` →
  `HANDSHAKE_REPLAY_DETECTED`. So duplicate dispatch means either (a) two
  distinct envelopes/counters were encrypted and sent (sender-side `OutboxWorker`
  retry/resend), (b) duplicate event subscription/dispatch in the receiving
  harness, or (c) a stale pre-forget envelope redelivered across drains after a
  session wipe — (c) explains Phase 5's spurious healing re-initiation but not a
  duplicate dispatch on an unbroken session. Investigate **both** the Postgres
  relay store's drain/ack atomicity (Signal-Server acks/deletes by envelope GUID)
  **and** sender outbox retry + harness event wiring. Production impact:
  duplicate chat messages, OPK/PQOPK depletion from spurious healing handshakes,
  session archive churn.
- **Decryption-error receipts leak to unapproved contacts (pre-existing):**
  `IsReceiptEmissionAuthorizedAsync` (`InboundIngressPipeline.cs:246`) returns
  `true` for *any* non-null contact — `PendingApproval` and `Rejected` contacts
  still get receipts (Signal suppresses receipts for unaccepted message
  requests). Tighten to exclude non-`Active`/`PendingOutbound` states.

### Medium / hygiene

- Lost share-back leaves initiator pending until peer's next send (dispatch
  failure, `DiscardSilently`, initiator retry while `PendingAcceptance` —
  `UnacknowledgedPreKeyState`, `HandshakeInitiator.cs:208-216`).
- Reverse-direction mid-gap: B→A message after A's forget, before re-handshake →
  `SessionNotFound` → decryption-error receipt → `RecoverResendableSessionAsync`
  (`InboundIngressPipeline.cs:357-420`) heals; verify coverage or file a test issue.
- Unit test for `placement == Archived` share-back suppression (simultaneous
  initiation) — constructible via `_handshakeInitiator` + tie-break-losing
  `BuildAliceEnvelope`.
- `DEC-REHANDSHAKE-SHARE-BACK`/`DEC-GREETING-CONSENT-STAGING`: consider documenting
  that the active-group-co-member carve-out also applies to `Rejected` contacts.
