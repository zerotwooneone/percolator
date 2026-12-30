# Percolator.Relay — Internet Exposure Hardening Ticket Backlog

**Goal:** harden a `percolator-relay serve` instance so it can be safely exposed to the
public internet on the canonical Percolator port range (TCP **5100–5199**, per
`DEC-CANONICAL-PORT-RANGE` in `source/DecisionRegister.md`; relay default: TCP 5100 +
UDP 3478 for STUN).

**Method:** every ticket is a deep dive — trace the handler end to end, write down how the
endpoint could be exploited by an unauthenticated internet attacker and by a malicious
tenant, then perform a security review and a performance/resource-exhaustion review.
There is one ticket per exposed request message type, plus cross-cutting platform tickets.

**Priorities:** `P0` = must be resolved before binding `0.0.0.0` to the internet.
`P1` = strongly recommended before exposure. `P2` = defense-in-depth / follow-up.

## Exposed surface inventory (verified against `KestrelPeerTransportServer` + `ServeComposition`)

| Listener | Bind | Surface | Auth model |
|---|---|---|---|
| gRPC transport | TCP 5100 (default), TLS 1.3, HTTP/2 only | 5 services / 30 RPCs | Message-level bearer tokens only (drain token, UAK, group-send token, upload token, transfer credential, zk proofs). No mTLS. Ephemeral self-signed server cert, client-side TOFU. |
| STUN responder | UDP 3478 | RFC 5389 binding responses | None; per-source-IP token bucket (`UdpStunResponderService`) |
| Postgres | egress only | mailbox, prekey, group, profile, blob metadata | `SSLMODE=Require`, split DDL/DML roles |
| `admin registrations` CLI | local only | approve/reject/block pending mailboxes | Postgres creds; no socket |
| `healthcheck` verb | loopback TCP probe to 127.0.0.1:5100 | connect-only liveness | none |

Key code: `source/Percolator.Infrastructure/Transport/KestrelPeerTransportServer.cs`,
`source/Percolator.Infrastructure/Transport/Endpoints/*.cs`,
`source/Percolator.Infrastructure/Protos/*.proto`,
`source/Percolator.Relay/Composition/ServeComposition.cs`,
`source/Percolator.Relay/.env.example`,
`source/Percolator.Domain/Delivery/Hosting/RelayHostingPolicy.cs` (policy caps).

## Phase 2 — implemented fixes (branch `security/internet-hardening`)

Low-risk fixes landed; each still keeps its ticket open for the deeper
security/performance review unless noted `FIXED`.

| Fix | Tickets | Change |
|---|---|---|
| Groups feature gate | RH-012, RH-301–303 | `AnonymousGroupRelayEndpoint` now requires `IRelayHostingPolicyProvider` and rejects all 3 RPCs when `RelayFeatureFlags.Groups` is disabled. Test added (`Endpoint_WhenGroupsFeatureDisabled_DeniesAllRpcs`). |
| `SwarmUnregister` credential | RH-402 | `SwarmUnregisterRequestProto` gained `relay_transfer_credential` (field 3); endpoint validates it via `RelayEphemeralTokenStore` (same as `Announce`); `IDistributedTrackerPort.UnregisterAsync` + `GrpcSwarmTrackerClient` resolve/pass the credential (shared `ResolveTransferCredentialAsync`). New tests in `ExchangeSwarmTrackerEndpointTests`. Residual: credential proves tenancy, not peer ownership — in-swarm griefing still possible; owner-binding is a design decision for phase 3. |
| Internal error sanitization | RH-005 | `GetProfile`/`UploadProfile` catch-alls and the MRM parse failure no longer echo `ex.Message`/exception type to callers; `Internal` statuses now carry stable domain `Error.Code` tokens (was `Error.Description`) in `IssueAuthCredential` + group endorsement paths. Residual: account/device existence oracles remain (design decision). |
| Rate-limiter coverage | RH-003, RH-204, RH-206–215 | Every drain-token-authenticated RPC now consumes the per-(account, op) limiter: `PublishPreKeyBundle`, `GetPreKeyStatus`, `IssueAuthCredential`, `GetDeliveryCertificate`, `GetUploadForm`, `GetDeviceProvisioningCode`, `LinkDevice` (keyed on claimed owner id — throttles code-guess attempts against a target account), `UnlinkDevice`, `ListDevices`, `DeleteAccount`. Residual: no pre-auth/per-IP limiting; unauthenticated surface still unthrottled (RH-003 core fix). |
| Mailbox stream auth deadline | RH-201 | `ConnectMailboxStream` now bounds the pre-auth wait with a 30s deadline (`MailboxStreamAuthTimeout`), closing the free stream-slot hoarding path. Residual: post-auth stream hoarding/slow-consumer review remains. |
| Verified — no fix needed | RH-301, RH-108, RH-210, RH-207 | `MutationLocks` entries are refcount-reclaimed at 0; blob upload enforces cumulative `totalBytes > authorizedMaxBytes` (min of token ceiling and 100 MiB); `expires_at_utc` is server-set to `policy.EnvelopeTtl` on both enqueue paths (client hint ignored). |

Phase 2 test status: `Percolator.Infrastructure.Tests` 536/539 (3 failures
pre-exist identically on `main` — two Windows-path persistence tests +
`KestrelPeerTransportServer_AcceptsClientConnectionOverTofuTls13` stale-DI test);
`Percolator.Relay.Tests` 272/272; `Percolator.Apps.FileTransfer.Tests` 82/82;
`ApplicationIntegrationTests` swarm/tracker/pipe legs 4/4 (real gRPC + Docker).

## Global findings already confirmed (fold into the tickets below)

- `IAuthenticatedMemberRateLimiter` ~~is applied on 3 of 30 RPCs only~~ — **phase 2:** now
  covers every drain-token-authenticated RPC. **Still open (RH-003):** zero
  pre-auth/per-IP throttling on the unauthenticated surface.
- ~~`AnonymousGroupRelayEndpoint` never calls `IsFeatureEnabled`~~ — **phase 2 FIXED:**
  all 3 group RPCs gated on `RelayFeatureFlags.Groups`.
- ~~`SwarmUnregisterRequestProto` carries no credential~~ — **phase 2 FIXED:** now requires
  a valid `relay_transfer_credential` (tenant-level auth; per-peer ownership still open).
- ~~`StatusCode.Internal` responses echo `ex.GetType().Name`/`ex.Message`~~ — **phase 2
  FIXED:** exception details no longer cross the wire; `Internal` carries stable
  `Error.Code` tokens only.
- `envelope_type = 2` (`PLAINTEXT_CONTENT`) is accepted into mailbox storage.
- Drain tokens are **client-chosen** 32-byte values in `RegisterMailbox`/`LinkDevice` —
  no server-side entropy/quality gate verified.
- `AnonymousGroupRelayEndpoint.MutationLocks` is a static `Dictionary<ChannelId, RefCountedLock>`
  — verify lock entries are reclaimed, else per-group memory growth is unbounded.

---

## A. Platform & cross-cutting tickets

### RH-001 — Transport exposure boundary & canonical port enforcement — `P0`
- **Surface:** `KestrelPeerTransportServer` listener; `ServeBindEndpoint`; `ServeEnvBinder` (`TRANSPORT__PORT`, `TRANSPORT__BINDADDRESS`, default `0.0.0.0`).
- **Deep dive:** `ServeBindEndpoint.Parse` accepts any port 1–65535 — it does not constrain the bind to the canonical 5100–5199 range an internet-facing relay is expected to occupy. Ephemeral self-signed cert means the only channel authentication is client-side TOFU via `GetRelayIdentity` PoP — verify no code path downgrades TLS, allows HTTP/1.1, or serves gRPC over cleartext. Confirm no gRPC reflection, no `MapGet`/static files, no health HTTP endpoint is mapped into this WebApplication.
- **Security review:** TLS 1.3 only (`SslProtocols.Tls13`) — verify cipher/ALPN surface; cert lifetime/rotation semantics of `ITransportCertificateProvider`; bind-address validation (reject `0.0.0.0` in prod? document expectation); what happens if preferred port collides.
- **Performance review:** connection-per-IP tracking absent; slow-TLS-handshake cost; confirm `MaxConcurrentConnections` enforcement is pre-request.
- **Done when:** port range enforced or explicitly documented waiver; TLS surface documented; probe results (nmap/openssl s_client/grpcurl) recorded.

### RH-002 — HTTP/2 & Kestrel flood hardening — `P0`
- **Surface:** Kestrel HTTP/2 layer under all 30 RPCs; H-1 limits bound via `LIMITS__*`.
- **Deep dive:** Enumerate HTTP/2 flood classes against current limits: CONTINUATION/header floods, RST_STREAM floods, PING floods, SETTINGS floods, WINDOW_UPDATE/flow-control stalls, PRIORITY/dependency attacks, and `MaxStreamsPerConnection` churn. Defaults ship 2048 conns / 256 streams — recompute memory per connection and worst-case footprint vs `DOTNET_GCHeapHardLimit` (384 MiB).
- **Security review:** request/header timeouts (Kestrel `RequestHeadersTimeout`, `KeepAliveTimeout`), `MaxRequestHeaderCount/Size`, TLS handshake timeout; confirm `KeepAlivePingDelay/Timeout` actually terminate dead peers.
- **Performance review:** per-stream/per-connection allocation cost; half-open stream accounting; GOAWAY/drain behavior under churn.
- **Done when:** flood test results + tuned limits documented; no unbounded resource per remote input.

### RH-003 — Pre-auth & per-IP rate limiting — `P0`
- **Surface:** all RPCs, but especially `UnauthenticatedDeliveryService` (no caller identity to key on).
- **Deep dive:** `InMemoryAuthenticatedMemberRateLimiter` keys on `OwnerIdentityId` — it cannot throttle pre-auth work: protobuf parse, signature verification, token lookup, DB reads for unknown accounts. An attacker can burn CPU/DB connections at line rate on `EnqueueMailbox`, `FetchPreKeyBundleAnonymous`, `GetRelayIdentity`, `RegisterMailbox`, zk-proof verification, etc.
- **Security review:** per-IP/token-bucket middleware or interceptor before handler dispatch; distributed-IP evasion; interaction with NAT'd legitimate users; failure mode under limiter map exhaustion (cf. `MaxTrackedRateLimitIps` cap on STUN path).
- **Performance review:** limiter lookup cost on hot path (must stay exception-free per `DEC-RESULT-DRIVEN-INGRESS`); memory bound for tracked IPs.
- **Done when:** every RPC has a documented, tested pre-auth cost ceiling.

### RH-004 — Bearer credential model review (drain token / UAK / tokens) — `P0`
- **Surface:** every drain-token-authenticated RPC; `RegisterMailbox`, `LinkDevice`.
- **Deep dive:** All tenancy auth is bearer tokens in message fields. No PoP per call — a stolen drain token = full mailbox read/drain/delete-equivalent surface. Threat model token exfiltration (malware, logs, backups), token brute force (client-chosen values — check for entropy floor, length-only checks), token rotation story (`existing_drain_token` rotation path), and constant-time comparison in `RelayEphemeralTokenStore`/drain-token validation.
- **Security review:** token storage at rest (hashed? plaintext column?), timing oracles on invalid tokens, rotation race windows, logout/revocation semantics.
- **Performance review:** token verification is a DB hit per call — connection-pool exhaustion via token-guess flood.
- **Done when:** entropy floor enforced on client-supplied tokens; constant-time compares verified; token theft blast radius documented.

### RH-005 — Error hygiene, oracles & information leakage — `P0`
- **Surface:** all RpcException paths.
- **Deep dive:** `Internal` statuses include `ex.GetType().Name - ex.Message` — remote callers get internal exception details (type names reveal persistence/library internals; messages may carry SQL/path/identifier data). Audit every catch-all. Also catalog distinguishable statuses that form oracles: `NotFound` vs `PermissionDenied` on `FetchPreKeyBundle*` lets callers enumerate registered accounts; `GROUP_SEND_TOKEN_INVALID` vs `UNAUTHORIZED_DELIVERY_TOKEN` distinguish token classes; `unregistered_recipient_ids` returns valid-ACI oracle.
- **Security review:** uniform external error surface; what the operator needs in logs vs what clients must see; account-existence oracles vs UX trade-offs (decide deliberately, document).
- **Performance review:** exception construction cost on flood paths — expected rejections must not throw (per `DEC-RESULT-DRIVEN-INGRESS`).
- **Done when:** no exception detail crosses the wire; oracle matrix documented and accepted.

### RH-006 — Registration & moderation pipeline — `P0`
- **Surface:** `REGISTRATIONSTRATEGY` (`ApprovalRequired` default), pending cap 1000 / TTL 7d, `admin registrations` CLI, `RelayPendingRegistrationPruner`.
- **Deep dive:** Attack = pending-registration flood to hit `MaxPendingRegistrations` and DoS legitimate onboarding; churn under the 7-day TTL; ACI squatting; sybil registrations to grow DB. Verify `Open` strategy bounds, `Closed` semantics, `AutoApproveLocalhost` can't be spoofed, and that `admin` verb truly binds no sockets and can't be reached remotely.
- **Security review:** PoP verification before any persistence; pending-row data minimization; blocked-decision persistence; moderation audit trail.
- **Performance review:** approval queue scan cost; pruner batching; DB index on pending lookups.
- **Done when:** flood test shows bounded DB growth + zero legitimate-tenant starvation beyond documented cap.

### RH-007 — Blob store filesystem & quota hardening — `P1`
- **Surface:** `LocalFileChunkStore`, `FileSystemBlobRootInitializer`, `RelayBlobRetentionPruner`, staging dir inside `BLOBROOT` (5 GiB default quota, 7d TTL).
- **Deep dive:** Path-safety of blob-id → filesystem mapping (32-byte hex — verify no traversal possible); staging `.percolator-part` orphan accumulation on client aborts; quota enforcement vs in-flight uploads (TOCTOU: quota checked at token issuance vs bytes written); fd/directory-entry exhaustion via many small blobs; concurrent same-blob-id upload races; pruner correctness under clock skew.
- **Security review:** blob-id = SHA-256(content) — confirm integrity check order (hash after full stream, before commit); dedup overwrite semantics; blob-root mount isolation.
- **Performance review:** disk-write amplification, fsync policy, enumeration cost of retention sweep at quota scale.
- **Done when:** disk usage provably bounded under adversarial upload patterns.

### RH-008 — Postgres security & resilience posture — `P1`
- **Surface:** `PERCOLATOR_RELAY__POSTGRES__*`, pool size 20, split migrate/serve roles.
- **Deep dive:** `SSLMODE=Require` (not VerifyFull) — MITM on the DB network still possible; credential handling (`PASSWORDFILE` preferred); pool exhaustion by concurrent RPCs queuing on 20 connections → request pileup; command timeout 30s on hot path; injection surface via parameterized queries (verify no string-built SQL); transaction isolation under concurrent mailbox/group mutations.
- **Security review:** DML-only role for serve; row-level data minimization; what plaintext metadata the operator can read by design.
- **Performance review:** slow-query DoS via crafted inputs (large IN-lists from MRM recipients); index coverage for hot queries; pool starvation metrics.
- **Done when:** TLS verify-full recommended path documented; pool/timeout limits validated under load.

### RH-009 — Secrets, key material & identity pinning — `P0`
- **Surface:** `SECRETS__*` mounted files (signing key, server secret params), `RELAYIDENTITYID` pin, `RelaySecretGenerator` (mode 0400), `SecretFileReader`.
- **Deep dive:** Who can read `/run/secrets` inside/outside container; key rotation procedure for Ed25519 signing key (identity changes → all clients re-TOFU — design acceptable?); zkgroup `server_secret_params` compromise = forge credentials — document blast radius; zeroization coverage (`CryptographicOperations.ZeroMemory` used on public-key path — check private paths too); pin enforcement (`RelaySecretsOptions.Validate` fails closed).
- **Security review:** file perm enforcement at read time; accidental env/arg/logging of secrets; backup exposure.
- **Performance review:** n/a beyond startup; verify fail-closed behavior has no partial-start window.
- **Done when:** rotation runbook + compromise blast-radius doc; zeroization audit clean.

### RH-010 — Logging, telemetry & privacy clamp — `P1`
- **Surface:** `AddPrivacyClampedLogging` (Warning floor) on both hosts; `RelayOpsSummaryLogger` (60s aggregate counters); `RelayOpsSnapshotProvider`.
- **Deep dive:** Confirm no identifier (ACI, drain token, blob id, peer id, IP) or ciphertext bytes reach logs at any level — including exception messages passed to loggers and gRPC's own server logging inside the inner WebApplication. Verify ops snapshot contains only aggregate counters. Check log-injection via attacker-controlled strings (e.g. MRM parse error messages embedding `ex.Message`).
- **Security review:** what a compromised log pipeline reveals; metadata-minimization goals vs `IU-METADATA-MINIMIZATION`.
- **Performance review:** per-request logging allocations; summary logger cadence.
- **Done when:** fuzz/logging audit shows no sensitive material; ops counters sufficient for incident triage.

### RH-011 — Container & deployment hardening — `P1`
- **Surface:** `Dockerfile`, `docker-compose.yml`, `dev-secrets.sh`, published ports, `DOTNET_GCHeapHardLimit`, healthcheck.
- **Deep dive:** Run user (root?), writable mounts (`BLOBROOT` + `/tmp` only?), read-only rootfs, dropped capabilities, seccomp, `no-new-privileges`, image base CVE surface, published `0.0.0.0` mapping vs host firewall; healthcheck TCP-connect is liveness-only (accepts even pre-ready socket — acceptable?); secret file mounts vs env leakage into `/proc/*/environ`.
- **Security review:** egress needs (Postgres + STUN replies only — can egress be restricted?); restart policy under crash loops; volume perms on secrets dir.
- **Performance review:** GC heap hard limit vs workload; mem_limit OOM behavior under flood.
- **Done when:** hardened compose/ops doc; container survives standard hardening checklist.

### RH-012 — Feature-flag attack-surface reduction — `P1`
- **Surface:** `RelayFeatureFlags` gating (`DefaultCore = PreKeys|Profiles|Blobs|Groups`; SwarmTracker/TransferPipe opt-in).
- **Phase 2 FIXED:** `AnonymousGroupRelayEndpoint` now gates all 3 RPCs on `RelayFeatureFlags.Groups` (covered by `Endpoint_WhenGroupsFeatureDisabled_DeniesAllRpcs`).
- **Deep dive:** ~~`AnonymousGroupRelayEndpoint` lacks `IsFeatureEnabled(Groups)` checks — add them.~~ Audit every endpoint for flag coverage; document minimal recommended flag set for internet exposure (recommend default-off for `TransferPipe` — ~160 MiB/s relayed bandwidth noted in `.env.example`).
- **Security review:** disabled-feature responses must not leak internals; flag changes vs in-flight streams.
- **Performance review:** flag check placement before expensive work.
- **Done when:** every RPC gated; minimal-exposure profile documented.

---

## B. `UnauthenticatedDeliveryService` — anonymous ingress (highest exposure)

Impl: `source/Percolator.Infrastructure/Transport/Endpoints/UnauthenticatedDeliveryEndpoint.cs`
(unauthenticated; tokens are bearer credentials embedded per-message)

### RH-101 — `EnqueueMailbox` (`EnqueueMailboxRequestProto`) — `P0`
- **Auth:** `delivery_token` (16B account UAK) *or* `group_send_token` — both bearer, both forgeable-class secrets; no caller identity.
- **Deep dive:** Spam/abuse vector — anyone holding a target's UAK can flood their mailbox up to `MaxMailboxBytes` (64 MiB) × mailbox TTL (14d). Token-guess flood at line rate (16B token = infeasible brute force, but verify constant-time compare + DB lookup cost per guess). `device_envelopes` map lets one call write many envelopes — fan-out amplification vs per-call quota accounting (verify each device's size counts). `mismatched_devices` response is a **device-list oracle**: response reveals which devices exist/are stale for a target ACI. `envelope_type=2 PLAINTEXT_CONTENT` stores attacker-controlled plaintext — decide if that's acceptable on an internet relay. `ephemeral`/`urgent` flags — do they alter storage/priority paths abusably? `expires` unbounded?
- **Security review:** mismatched-device oracle necessity; plaintext envelope policy; token invalid-vs-unknown indistinguishability; per-target/per-IP enqueue caps.
- **Performance review:** payload size ceiling vs 4 MiB gRPC max; per-envelope DB write cost under flood; mailbox quota check ordering vs parsing cost.

### RH-102 — `SendMultiRecipientMessage` (`SendMultiRecipientMessageRequestProto`) — `P0`
- **Auth:** `group_send_token` (serialized GroupSendFullToken) only.
- **Deep dive:** One request → N recipient writes: maximal single-RPC amplification. Deep-dive the 0x23 MRM parser for panic/OOB/CPU-bomb inputs (malformed headers, huge recipient lists, duplicate devices — duplicates checked, but at what cost?). `unregistered_recipient_ids` in the response enumerates which ACIs are registered — mass account-existence oracle fed by attacker-chosen ACI lists. Group-send token validation cost per call (crypto verify? DB?). Expiry/ephemeral semantics same as RH-101.
- **Security review:** token scope (which group/members it authorizes); recipient-count ceiling; oracle necessity vs Signal parity.
- **Performance review:** parse+verify before or after any rate limit (none today); worst-case fanout write amplification to Postgres.

### RH-103 — `FetchPreKeyBundleAnonymous` (`FetchPreKeyBundleAnonymousRequestProto`) — `P0`
- **Auth:** `delivery_token` or `group_send_token`.
- **Deep dive:** Anonymous PQOPK dispense → **pre-key pool starvation** (`HAZ-PREKEY-POOL-STARVATION`): drain a victim's 100-key pool with a valid UAK or group token; last-resort PQSPK fallback means key reuse — verify dispensing-not-deleting semantics is intentional and can't be abused to force last-resort usage permanently. Account-existence oracle via `NotFound` vs token errors ordering (which is checked first — token or existence?). No rate limit today.
- **Security review:** distinguishability of "bad token" vs "no account"; signed-prekey signature integrity on serve path; device targeting (`device_id` optional).
- **Performance review:** DB read + key-claim write per fetch; pool-depletion write cost; concurrency on same PQOPK row.

### RH-104 — `GetProfile` (`ProfileFetchRequestProto`) — `P1`
- **Auth:** none — 32-byte `blinded_locator` is the sole capability.
- **Deep dive:** Fully unauthenticated read: profile-existence oracle (`found=false`), revision/expiry metadata leak to anyone holding a locator; locator-enumeration feasibility (256-bit — fine) but locator leak channels (logs? referrals?) magnify exposure. Response returns stored `expires_at_utc` — check for info leak vs uploader intent. `Internal` catch-all echoes exception details (RH-005).
- **Security review:** timing side channel found-vs-not-found; cache semantics; metadata minimization.
- **Performance review:** DB point-lookup under flood; response fixed 1040B — bandwidth amplification ~40× request size; per-IP limiting absent.

### RH-105 — `UploadProfile` (`ProfileUploadRequestProto`) — `P0`
- **Auth:** `upload_token` (single-use, from `GetUploadForm`) + `write_token` (32B profile secret).
- **Deep dive:** Token-consume ordering: is `upload_token` consumed before or after `write_token` validation — can an attacker burn single-use tokens without owning the profile (token DoS)? Write-token brute force (constant-time compare?), revision monotonicity enforcement (replay old revision → rollback?), `expires_at_utc` attacker-controlled — far-future pin → unbounded retention; oversized ciphertext rejected (fixed 1040B — good). Slot-per-locator storage bound — can one account mint unbounded locators via unbounded `GetUploadForm`?
- **Security review:** revision counter/rollback semantics; expiry ceiling; token single-use atomicity (TOCTOU under concurrent uploads).
- **Performance review:** row upsert cost; expiry index for prune; storage quota accounting.

### RH-106 — `DeleteProfile` (`ProfileDeleteRequestProto`) — `P1`
- **Auth:** `write_token` only.
- **Deep dive:** Griefing delete if write_token leaks (channel: token stored where client-side?). No rate limit → token brute-force flood (constant-time compare?). Deletion auditability; does delete also purge blobs/revisions? Partial-failure semantics.
- **Security review:** same oracle questions as RH-105; delete requires only 32B bearer.
- **Performance review:** trivial — but verify no full-table scan in lookup.

### RH-107 — `DownloadBlindBlob` (`BlindBlobDownloadRequestProto`, server-streaming) — `P0`
- **Auth:** none — 32-byte `blob_id` (content hash) is the capability.
- **Deep dive:** Open read proxy: anyone with a hash streams the blob — check per-connection download caps, concurrent-stream caps, total egress accounting. Bandwidth exhaustion = direct hosting cost. Slow-read attack: client reads at 1 B/s holding streams+file handles open (HTTP/2 flow control doesn't bound server time). `NotFound` response embeds the blob id — fine, but check error-string formatting cost. Blob-integrity guarantee: does the store re-verify content hash on read (corrupt on-disk data served)? Resumability/range abuse.
- **Security review:** is blob knowledge alone intended as access control (document); enumeration impossible at 256-bit but hot-linked blob_id distribution is realistic.
- **Performance review:** chunk size, stream backpressure, disk-read throughput per stream, per-IP egress cap — none today.

### RH-108 — `UploadBlindBlob` (client-stream `BlindBlobChunkProto`) — `P0`
- **Auth:** `upload_token` on first chunk (single-use from `GetUploadForm`).
- **Deep dive:** Slow-upload DoS — stream forever at minimum rate holding a staging file + stream slot (no total-duration deadline seen; only `PipeIdleTimeout` exists on pipes — verify an equivalent upload deadline). Chunk-index validation (monotonic from 0 — enforced?), `is_final_chunk` honor, declared `blob_id` consistency across chunks (checked), SHA-256 mismatch → abort (verified at line ~742). Orphan `.percolator-part` accumulation on abort (initializer sweeps on boot only — runtime orphan accumulation?). Token consume ordering vs blob size (consume at first chunk — can a multi-GB stream follow a token issued for `max_bytes` smaller? verify `TryConsumeUploadFormToken` binds byte ceiling).
- **Security review:** dedup/preimage semantics — attacker re-uploads known blob-id; overwrite policy of existing blobs.
- **Performance review:** max in-flight uploads, disk write throughput under parallel floods, hash compute cost, per-stream buffer memory.

---

## C. `AuthenticatedRelayService` — drain-token tenancy

Impl: `source/Percolator.Infrastructure/Transport/Endpoints/AuthenticatedRelayEndpoint.cs`

### RH-201 — `ConnectMailboxStream` (bidi stream: `MailboxStreamClientMessage` ↔ `MailboxStreamServerMessage`) — `P0`
- **Auth:** challenge-response on stream open (PoP) + per-device `drain_token` in `AuthResponseProto`.
- **Deep dive:** Long-lived stream hoarding — each stream pins a connection slot + broker subscription + queue-drain cursor; N streams per account allowed? (256 streams/conn cap helps; **phase 2:** pre-auth wait is now bounded by a 30s `MailboxStreamAuthTimeout` deadline — post-auth hoarding still open). Slow-consumer: client never reads → server buffers envelopes? `queue_empty` marker semantics. Ack abuse (`MailboxAckProto.queue_id` guessing — queue ids relay-assigned; can an ack for another tenant's id be injected?). Auth-response timing oracle; re-auth/drain-token rotation mid-stream; disconnect → queue cursor semantics (re-delivery amplification). Presence signal: stream connect/disconnect reveals online status to operator (accepted by design?).
- **Security review:** challenge nonce replay; per-stream authz scoping (can stream read another device's queue?); broker fan-out correctness.
- **Performance review:** per-stream memory, notification broker scalability, reconnect-storm cost (mobile clients flapping), drain write amplification.

### RH-202 — `GetRelayIdentity` (`GetRelayIdentityRequest`) — `P0`
- **Auth:** none — unauthenticated TOFU probe returning relay pubkey + PoP signature over caller's `challenge_nonce`.
- **Deep dive:** **Relay signing oracle**: server signs `"Percolator.RelayIdentityPop.v1" || pubkey || nonce` for any nonce — domain separation should prevent cross-protocol reuse, but verify the exact preimage bytes and that no other signing path shares the key/prefix. Replay value is nil (nonce chosen by prover), but the endpoint is free Ed25519 sign-on-demand — CPU cost asymmetry small; still rate-limit. Nonce must be 32B (enforced). Does response let attackers enumerate relay identity pre-auth — intended (TOFU).
- **Security review:** domain-separated preimage correctness; key-use separation from `GetDeliveryCertificate`/`server_signature` group signing — same key? Document.
- **Performance review:** trivial CPU; needs only per-IP throttle.

### RH-203 — `RegisterMailbox` (`RegisterMailboxRequest`) — `P0`
- **Auth:** account-IK PoP (`pop_signature` 64B over first-time claim); none for rotation via `existing_drain_token`.
- **Deep dive:** Sybil registration → pending-queue flood (cap 1000, TTL 7d — but that's ~143/day of free spam slots); `ApprovalRequired` default means human moderation per registration — operator DoS via queue spam. ACI squatting: claim arbitrary 16B owner_identity_id — PoP proves IK ownership but **ACI is self-asserted** — verify ACI is derived from identity key, not chosen freely (if freely chosen: collision/squat/impersonation-of-unregistered-ACI attacks). Client-chosen `drain_token`/`delivery_token` entropy — weak-token gate absent? Rotation path: `existing_drain_token` bearer → whoever holds old token rotates to new — theft persistence. `identity_key` pinning on re-register; `registration_id` range checks.
- **Security review:** PoP preimage/domain separation; blocked-ACI re-registration; identity-key substitution on re-register.
- **Performance review:** Ed25519 verify + DB insert per attempt; pending-cap bookkeeping race under concurrency.

### RH-204 — `PublishPreKeyBundle` (`PublishPreKeyBundleRequest`) — `P0`
- **Auth:** `drain_token` (bearer).
- **Deep dive:** Expensive verification per publish: `prekey_signature` Ed25519 verify + per-PQOPK signature verify (each `PqPreKeyProto` carries a 64B signature over a 1569-byte key, up to `MaxOneTimePreKeysPerIdentity`=100) → CPU-bound batch verify. **Phase 2:** now consumes the per-(account, op) rate budget (120/min) — residual crypto-CPU cost within that budget still needs quantifying. Storage amplification: repeated publishes rewrite up to ~157KB key material per call. `identity_key` pinned-on-first-publish — race on first publish (two publishes, different IK). `signed_prekey_id`/`key_id` collision semantics; `registration_id` consistency vs RegisterMailbox; PQSPK vs PQOPK handling; empty `one_time_prekeys` allowed — publish-with-empty to neuter own pool?
- **Security review:** signature domain separation for pq signatures; key_id reuse; stale-bundle overwrite semantics.
- **Performance review:** batch-verify cost bound; write size cap; consider publish-frequency cap per account.

### RH-205 — `GetPreKeyStatus` (`GetPreKeyStatusRequest`) — `P2`
- **Auth:** `drain_token`.
- **Deep dive:** Low-risk read of own counts (`one_time_prekey_count`, `pq_one_time_prekey_count`). Token-only auth — no abuse beyond info already owned. Verify it can't be used to distinguish drain-token validity vs missing bundle (oracle for token guessing: `found=false` vs `PermissionDenied` ordering).
- **Security review:** response minimality; no cross-account data.
- **Performance review:** point read; no concerns.

### RH-206 — `FetchPreKeyBundle` (`FetchPreKeyBundleRequestProto`) — `P0`
- **Auth:** `drain_token`; **one of only 3 rate-limited RPCs** (120/min window 60s — verify actual parameters).
- **Deep dive:** Authenticated variant of pool starvation — a single tenant can drain *any* target's PQOPK pool at limiter rate; is the limiter keyed per-caller only (not per-target) → distributed attack across accounts still works. `target_device_id` optional — device enumeration via `NotFound` variants. Atomicity of PQOPK claim (concurrent fetch → same key twice? row-lock/CAS semantics). Last-resort PQSPK dispense-when-empty — indefinite reuse: confirm signaling intent.
- **Security review:** same oracle matrix as RH-103; association metadata (caller→target) visible to relay — `HAZ-FIRST-CONTACT-ASSOCIATION` accepted?
- **Performance review:** limiter correctness under concurrency (in-memory, single instance); claim transaction cost; 120/min × tenants aggregate load.

### RH-207 — `SendInitialHandshake` (`SendInitialHandshakeRequestProto`) — `P1`
- **Auth:** `drain_token`; rate-limited.
- **Deep dive:** Any tenant can enqueue sealed-sender envelopes to arbitrary `recipient_identity_id` — harassment/abuse vector within rate budget; `expires_at_utc` caller-chosen — far-future pin to keep garbage resident vs `EnvelopeTtl` clamp (verify server clamps). Recipient device/registration fields let sender dictate routing — mismatched-device response leaks device roster (same oracle as RH-101). Caller→recipient association logged in relay metadata — privacy review.
- **Security review:** expiry ceiling; envelope size vs quota; whether recipient can distinguish/reject.
- **Performance review:** mailbox write cost; quota accounting per recipient.

### RH-208 — `IssueAuthCredential` (`IssueAuthCredentialRequest`) — `P1`
- **Auth:** `drain_token`.
- **Deep dive:** zkgroup `AuthCredentialWithPniResponse` issuance — credential farming (unbounded issuance → batch harvest for later anonymous use); `redemption_time_epoch_seconds` must be UTC-midnight aligned (enforced) — verify range bound (can't request years-ahead credentials); issuance rate limit absent. Unconfigured path returns `Unimplemented` — fine, but ensure config detection is startup-fail-closed vs per-call. Compromise of `server_secret_params` makes these forgeable (see RH-009).
- **Security review:** credential TTL granularity abuse; linkability guarantees rely on params correctness.
- **Performance review:** zk credential issuance cost per call — significant crypto; needs rate limit.

### RH-209 — `GetDeliveryCertificate` (`GetDeliveryCertificateRequest`) — `P1`
- **Auth:** `drain_token`.
- **Deep dive:** Issues libsignal `SenderCertificate` signed by relay key — sealed-sender trust root. Can a tenant farm certificates with attacker-chosen parameters (certificate contents — what's embedded: identity, device, expiry)? Cert TTL; serial/uniqueness; can certs be used to impersonate other tenants' devices (verify subject binding to caller's ACI/device). Relay signing-key use here vs RH-202 — domain separation of signatures.
- **Security review:** subject binding; expiry floor/ceiling; farmed-cert revocation (none — TTL is the bound).
- **Performance review:** sign+serialize per call — add to rate-limit list.

### RH-210 — `GetUploadForm` (`GetUploadFormRequest`) — `P0`
- **Auth:** `drain_token`.
- **Deep dive:** Mints 32-byte single-use upload bearer tokens with a caller-declared `max_bytes` ceiling — **token farming**: hoard N tokens → aggregate upload capacity N×ceiling bypassing per-token bound (verify `RelayEphemeralTokenStore` caps outstanding tokens per account + TTL). `max_bytes` upper bound enforced server-side? Negative/huge `int64` inputs. Token → blob/profile consume linkage (any token usable for both surfaces?). No rate limit on minting.
- **Security review:** token entropy (server-generated CSPRNG?), outstanding-token cap, expiry, single-use atomicity, cross-surface scope.
- **Performance review:** token store memory growth; issuance cost trivial → flood minting.

### RH-211 — `GetTransferRelayCredential` (`GetTransferRelayCredentialRequest`) — `P1`
- **Auth:** `drain_token`; rate-limited.
- **Deep dive:** Issues **reusable TTL** bearer token (not single-use) accepted by SwarmTracker Announce + OpenPipe. TTL length vs reuse window — stolen credential = bandwidth theft until expiry; verify expiry returned is enforced at consume time (`ValidateTransferCredential`). Credential scope: same token on Announce+Pipe+any future consumers — least-privilege split needed? Volume of issuance at 120/min × TTL = effective concurrent credentials.
- **Security review:** binding to account/device for audit; revocation on abuse; TTL ceiling.
- **Performance review:** validation cost per pipe/announce call; store size growth.

### RH-212 — `GetDeviceProvisioningCode` (`GetDeviceProvisioningCodeRequest`) — `P1`
- **Auth:** `drain_token`.
- **Deep dive:** Mints short-lived single-use provisioning codes consumed by `LinkDevice`. Code entropy/length vs online brute force through `LinkDevice` (is there a per-account attempt throttle on `LinkDevice`? — none today). Code farming → many valid codes outstanding (increase brute-force surface). `TryConsumeDeviceProvisioningCode(code, ownerIdentityId)` — verify code is scoped to issuing account (can another tenant consume my code?).
- **Security review:** code entropy ≥ ~80-bit or rate-limited guesses; single-use atomicity; expiry.
- **Performance review:** trivial mint; flood → store growth.

### RH-213 — `LinkDevice` (`LinkDeviceRequest`) — `P0`
- **Auth:** `provisioning_code` (single-use) — no drain token on the request!
- **Deep dive:** This is the **device-hijack surface**: possession of a valid code links a new device (with attacker-chosen `new_drain_token`) to the account. **Phase 2:** attempts are now rate-limited per claimed `owner_identity_id` (120/min) — combined with the 256-bit code space and 10-min TTL this makes online guessing infeasible. Max devices per account cap? `new_device_id` collisions/squatting; `new_registration_id` range; does linking notify/appear in `ListDevices` for the owner; can a code be replayed concurrently (TOCTOU on single-use consume)?
- **Security review:** code scope to `owner_identity_id`; post-link audit trail; unlink-ability of malicious device.
- **Performance review:** consume-attempt cost; brute-force throughput math.

### RH-214 — `UnlinkDevice` (`UnlinkDeviceRequest`) — `P1`
- **Auth:** `drain_token` of authenticated device; `target_device_id` selects victim device.
- **Deep dive:** Can a stolen/compromised secondary device unlink the primary (self-lockout / persistence-by-removal)? Should unlink-primary require extra proof? Can primary unlink itself (lockout)? What happens to target's in-flight stream and drain tokens — immediate revocation? Mass-unlink by a single compromised device.
- **Security review:** device-privilege model (primary vs secondary authority); audit; revocation propagation to mailbox stream + tokens.
- **Performance review:** trivial; revocation fanout cost.

### RH-215 — `ListDevices` (`ListDevicesRequest`) — `P2`
- **Auth:** `drain_token`.
- **Deep dive:** Read-only device roster — main risk is drain-token-only auth (a stolen token enumerates the account; detection aid for owners though). Verify no extra metadata leaks (registration ids only — fine).
- **Security review:** minimality ok; consider using response as anomaly-detection signal.
- **Performance review:** trivial.

### RH-216 — `DeleteAccount` (`DeleteAccountRequest`) — `P0`
- **Auth:** `drain_token` (primary device) **+** account-IK `pop_signature` + timestamp ±5min skew.
- **Deep dive:** Destructive — verify deletion completeness: mailboxes, prekey bundles, profiles, blobs, group state, pending registrations, swarm/pipe artifacts all purged. Replay within ±5min window after legitimate delete — harmless (already deleted) but check signature-malleability across other payloads (domain-separated preimage?). Does `timestamp_unix_seconds` get bound inside the signed payload (else signature is timeless → permanent delete-capability). Post-delete ACI re-registration — is a deleted account's ACI immediately re-claimable by anyone (hijack of recycled identity)? Blocked/latched decisions interaction.
- **Security review:** proof preimage includes timestamp + action tag; primary-device-only enforcement; tombstone/ACI-reservation policy decision.
- **Performance review:** cascaded delete cost — big accounts → long transaction; async vs sync deletion.

---

## D. `AnonymousGroupRelayService` — zk-presentation group state

Impl: `source/Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs`
**Missing feature gate:** add `IsFeatureEnabled(RelayFeatureFlags.Groups)` to all three RPCs (RH-012).

### RH-301 — `CreateGroup` (`CreateGroupRequest`) — `P1`
- **Auth:** `zk_presentation_proof` (blinded group credential) — no account identity.
- **Deep dive:** Group-count exhaustion — each create persists ledger state; is there a max-groups cap (none seen in `RelayHostingPolicy`)? `conversation_id` 16B self-chosen → squatting/collision against existing ids (verify create-on-existing-id rejected cleanly). `initial_pending_members` bounded by `MaxGroupMembers`; `zk_public_params` 1–500B validated; `encrypted_title` ≤2076B min-checked; timer exactly 33B. Zk-proof verify cost per call — crypto-CPU DoS without rate limiting (verify cost of `IZkGroupVerifier.Verify` vs typical Ed25519). Creator profile field 160B.
- **Security review:** proof binds creator to ciphertext (AddedBy stamping claimed — verify); params uniqueness/global params; genesis epoch semantics.
- **Performance review:** verify+insert cost; `MutationLocks` static dict growth on group churn — entry reclamation.

### RH-302 — `CommitRosterMutation` (`CommitRosterMutationRequest`) — `P0`
- **Auth:** `zk_presentation_proof`.
- **Deep dive:** Roster integrity is the core security property — deep-dive `base_epoch` optimistic-concurrency semantics (stale-epoch rejection, epoch fork/rollback possibilities), per-`ChannelId` lock correctness (`MutationLocks` — static dict; reclaim check + cross-instance behavior when scaled), each `GroupMutationAction`'s field requirements (`target_uuid_ciphertext`/`role`/`encrypted_field` presence rules — must-be-absent rules enforced?), authorization per action (can non-admin ciphertexts mutate?), endorsement issuance (`group_send_endorsements_response` — endorsement farming?), `server_signature` domain separation (channelId||revision||change_actions). Replay: same proof+payload resubmitted — idempotent or double-apply?
- **Security review:** verify zk proof actually authorizes claimed role for the action; member-add privacy (65B uuid ciphertexts); epoch monotonicity guaranteed by storage layer.
- **Performance review:** lock contention under mutation flood; proof-verify CPU; change_actions size bound.

### RH-303 — `FetchGroupState` (`FetchGroupStateRequest`) — `P1`
- **Auth:** `zk_presentation_proof`.
- **Deep dive:** Read amplification — response ships full roster (up to `MaxGroupMembers` × ~65-225B) + endorsements on every fetch; no rate limit → bandwidth amplification. Proof-gated read means the proof itself authorizes *membership visibility* — verify proofs are single-purpose/expiry-bound (stale proof replay by removed member → post-removal read? `HAZ-REMOVED-MEMBER-EAVESDROPPING` analogue at relay layer). Epoch probing: does response reveal `current_epoch` to stale/forged proofs?
- **Security review:** removed-member proof invalidation; endorsement issuance on read path — farming.
- **Performance review:** roster read cost; endorsement crypto per fetch; response size bound.

---

## E. `SwarmTrackerService` — rendezvous registry

Impl: `source/Percolator.Infrastructure/Transport/Endpoints/ExchangeSwarmTrackerEndpoint.cs`
(opt-in `SwarmTracker` flag; policy caps: 256 swarms, 64 peers/swarm, 5-min peer TTL)

### RH-401 — `Announce` (`SwarmAnnounceRequestProto`) — `P1`
- **Auth:** `relay_transfer_credential` (reusable TTL bearer from RH-211).
- **Deep dive:** Registry-flooding — with one valid credential: 256 swarms × 64 peers = 16k entries churning every 5-min TTL; re-announce refresh semantics (does re-announce extend TTL — deliberate keep-alive vs DoS?). `ephemeral_peer_id` self-chosen 32B — collision/impersonation of another peer's id (verify uniqueness enforcement + eviction rules). `peer_role` restricted to 1/2. Response leaks `stun_host`/`stun_port` — network-topology disclosure (intended for NAT traversal; confirm only when bound). `active_ephemeral_peer_ids` returns swarm roster — rendezvous-id knowledge = peer enumeration; who can learn rendezvous ids?
- **Security review:** credential→swarm binding (any credential joins any swarm — intended?); peer-id uniqueness; roster disclosure scope.
- **Performance review:** announce cost; registry memory bound; TTL sweep efficiency.

### RH-402 — `Unregister` (`SwarmUnregisterRequestProto`) — `P0`
- **Auth:** ~~none~~ **phase 2 FIXED:** now requires a valid `relay_transfer_credential` (32B reusable TTL bearer, same as `Announce`).
- **Phase 2 residual:** credential proves *tenancy*, not *peer ownership* — a malicious tenant can still unregister peers in swarms it can enumerate (peer IDs are disclosed in `Announce` responses). Full fix options for phase 3: bind peer entries to an unregister secret issued at announce, or key entries by announcing connection.
- **Deep dive:** ~~Confirmed gap: anyone knowing `(rendezvous_id, peer_id)` could remove the peer.~~ Now gated; remaining gap is the ownership-binding question above.
- **Security review:** ownership proof design for removal; `removed=false` vs `true` oracle (peer-presence oracle — minor).
- **Performance review:** trivial.

---

## F. `TransferPipeService` — raw relayed byte pipe

Impl: `source/Percolator.Infrastructure/Transport/Endpoints/ExchangeTransferPipeEndpoint.cs`,
`InMemoryTransferPipeBroker` (opt-in `TransferPipe` flag; caps: 16 concurrent pipes, 10 MiB/s/pipe, 2 GiB/session, 60s idle)

### RH-501 — `OpenPipe` (bidi stream `PipeChunkProto`) — `P0`
- **Auth:** `relay_transfer_credential` + 32B `rendezvous_token` on first frame only.
- **Deep dive:** Highest-cost endpoint — pure bandwidth relay (~160 MiB/s noted in `.env.example`); internet exposure = this is *the* abuse magnet for free egress. Deep-dive: first-frame deadline exists (`PipeIdleTimeout`) but after pairing is there a total session-time cap besides `MaxBytesPerSession`? Frame size cap (`MaxFramePayloadBytes`) enforced on first frame — verify enforced on **every** subsequent frame too. Pairing-token guessing: 32B random — fine, but initiator holds a slot while waiting (16-pipe cap → slot exhaustion by half-paired pipes; idle timeout 60s bounds it — verify initiator slot released on abort). Re-rendezvous-token reuse (two pipes same token), multi-join races (third party joins existing token — join consumes slot?). Payload forwarding — can frames be injected/mutated mid-pipe by anything but the two peers? Session byte cap enforcement mid-stream vs at-end accounting.
- **Security review:** credential reuse across many pipes (reusable TTL — one credential = up to 16 concurrent pipes?); metadata exposure of paired parties (relay sees both connection IPs — design acceptance).
- **Performance review:** per-pipe throughput cap enforcement mechanism; buffer memory per pipe; streaming loop cancellation on peer abort; GC pressure at 160 MiB/s.

---

## G. UDP STUN responder

Impl: `source/Percolator.Infrastructure/Transport/UdpStunResponderService.cs`
(UDP 3478; gated by `SwarmTracker` flag; per-IP token bucket, `MaxTrackedRateLimitIps` 4096)

### RH-601 — STUN binding responder — `P0`
- **Deep dive:** UDP = spoofable source IPs → (a) **amplification/reflection**: binding request ~20B → response ~32–48B — low amplification factor (~2×) but verify no larger-attributes path and no error-path bigger than request; (b) per-IP rate limit is trivially evaded by spoofed sources → does the limiter map growth get bounded by `MaxTrackedRateLimitIps` (4096) and what happens at cap (new IPs dropped — good? verify); (c) malformed-attr parsing — deep-dive the parser for OOB/loop/CPU bombs; (d) fingerprinting: STUN port announces "Percolator relay lives here" — decide if that's acceptable; (e) response contents — mapped address leaks internal network info? MAPPED-ADDRESS echoes requester IP — verify no other attrs.
- **Security review:** RFC 5389 compliance minimal surface (only Binding, no Allocate/TURN semantics); attr whitelist; source-IP spoof handling.
- **Performance review:** pps bound under flood (socket receive loop), limiter memory bound, response rate cap global not just per-IP.
- **Done when:** external scan shows only binding-response behavior; flood test bounded.

---

## Tracking & verification

- [ ] Every ticket above links to evidence: code refs, test results (flood/pentest), and a
      closed or accepted-risk disposition.
- [ ] Re-run the inventory after changes: `grep -rn MapGrpcService` +
      `service` blocks in `source/Percolator.Infrastructure/Protos/`.
- [ ] Threat-model deltas feed back into `source/RiskRegister.md` (`HAZ-*` entries)
      and `source/DecisionRegister.md` (`DEC-*`) per repo convention.
