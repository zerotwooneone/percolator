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
| STUN responder | UDP 3478 | RFC 5389 binding responses | None; 1s fixed-window per-source-IP counter (`Dictionary<IPAddress,…>`, `MaxTrackedRateLimitIps` 4096, `_rateLimits.Clear()` reset bug + raw-IP heap retention — see RH-601) |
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
| `SwarmUnregister` credential | RH-402 | `SwarmUnregisterRequestProto` gained `relay_transfer_credential` (field 3); endpoint validates it via `RelayEphemeralTokenStore` (same as `Announce`); `IDistributedTrackerPort.UnregisterAsync` + `GrpcSwarmTrackerClient` resolve/pass the credential (shared `ResolveTransferCredentialAsync`). New tests in `ExchangeSwarmTrackerEndpointTests`. **Phase 3 audit regression (MUST FIX):** (1) `ResolveTransferCredentialAsync` picks `registrations.SelectMany(r => r.Bindings).FirstOrDefault()`, leaking Persona A's `OwnerIdentityId` to unrelated relays (`SYS-ISOLATED-PERSONAS`, `HAZ-CROSS-RELAY-IDENTITY-CORRELATION`); (2) zero production callers pass `transferCredential` (5/6 omit `relayEndpoint`), firing an authenticated `GetTransferRelayCredential(OwnerIdentityId)` immediately before `Unregister` (temporal de-anonymization); (3) credential proves tenancy, not peer ownership — in-swarm griefing remains open. |
| Internal error sanitization | RH-005 | `GetProfile`/`UploadProfile` catch-alls and the MRM parse failure no longer echo `ex.Message`/exception type to callers; `Internal` statuses now carry stable domain `Error.Code` tokens (was `Error.Description`) in `IssueAuthCredential` + group endorsement paths. **Phase 3 resolved (Signal parity):** UAK paths must collapse missing-account/device + bad-UAK into `PermissionDenied` (fix `FetchPreKeyBundleAnonymous` pre-auth `NotFound`); `GroupSendFullToken` verified first may return `NotFound` / `unregistered_recipient_ids` / `MismatchedDevices`. |
| Rate-limiter coverage | RH-003, RH-204, RH-206–215 | Every drain-token-authenticated RPC now consumes the per-(account, op) limiter: `PublishPreKeyBundle`, `GetPreKeyStatus`, `IssueAuthCredential`, `GetDeliveryCertificate`, `GetUploadForm`, `GetDeviceProvisioningCode`, `LinkDevice`, `UnlinkDevice`, `ListDevices`, `DeleteAccount`. **Phase 3 audit regressions (MUST FIX):** (1) `LinkDevice` feeds unauthenticated caller-claimed `OwnerIdentityId` into `InMemoryAuthenticatedMemberRateLimiter` (which has zero key cap / zero eviction) → unbounded heap OOM DoS + 2 req/s targeted victim lockout; (2) all 11 authenticated RPCs query Postgres (`AuthenticateDeviceAsync`) *before* `_rateLimiter.TryConsumeAsync`, leaving the 20-conn DB pool exposed; (3) `FetchPreKeyBundle` 120/min caller-only budget still allows 50s PQOPK pool starvation (Signal uses bucket 6, 1/10m per `(caller, target)`). |
| Mailbox stream auth deadline | RH-201 | `ConnectMailboxStream` now bounds the pre-auth wait with a 30s deadline (`MailboxStreamAuthTimeout`), closing the free stream-slot hoarding path. **Phase 3 resolved (Signal parity):** enforce 1 active stream per `(owner_identity_id, device_id)` (newer displaces older), cap `MaxDevicesPerAccount` (Signal: 6), disconnect on unlink/delete/token-rotate, bound unacked window (256) + idle/write timeout, and fix unbounded `sentQueueIds` growth. |
| Verified — no fix needed | RH-301, RH-108, RH-210, RH-207 | `MutationLocks` entries are refcount-reclaimed at 0; blob upload enforces cumulative `totalBytes > authorizedMaxBytes` (min of token ceiling and 100 MiB); `expires_at_utc` is server-set to `policy.EnvelopeTtl` on both enqueue paths (client hint ignored). |

Phase 2 test status: `Percolator.Infrastructure.Tests` 536/539 (3 failures
pre-exist identically on `main` — two Windows-path persistence tests +
`KestrelPeerTransportServer_AcceptsClientConnectionOverTofuTls13` stale-DI test);
`Percolator.Relay.Tests` 272/272; `Percolator.Apps.FileTransfer.Tests` 82/82;
`ApplicationIntegrationTests` swarm/tracker/pipe legs 4/4 (real gRPC + Docker).

## Phase 3 — Execution plan (decisions settled in tickets below; inside-out)

**Execution model:** inside-out along the onion — Domain/QMS → Application ports →
Infrastructure stores → endpoint/transport wiring → consumers (FileTransfer app,
test harnesses, Simulator, Desktop). Land on `security/internet-hardening`
commit-by-commit. No backwards-compatibility constraints (pre-release): proto
fields may be required/renumbered, port signatures may change, DBs drop/recreate.

| Wave | Scope (tickets) | Items |
|---|---|---|
| **W1 — QMS + Domain foundation** | RH-001, RH-003, RH-004, RH-005, RH-201, RH-210, RH-213, RH-601 | Land the 7 QMS updates in `Tracking` below (DEC-CANONICAL-PORT-RANGE, SYS-PRE-CRYPTO-INGRESS-PROTECTION + DEC-SIGNAL-PARITY-RATE-LIMITING, DEP-INFRA-PREKEY-AVAILABILITY, DEP-INFRA-RELAY-DRAIN-TOKEN-DIGEST, DEP-INFRA-RELAY-MAILBOX-NOTIFICATION-BROKER + DEP-INFRA-MAILBOX-RETRIEVAL, INV-RELAY-PRIVACY-CLAMP, random-ACI DEC). `RelayEndpoint` strict `5100–5199` (`PortRange.DefaultDynamicRange`) + `RelayEndpointFallback.Canonical` fix. Policy fields on `RelayHostingPolicy`: `MaxDevicesPerAccount = 6`, stream unacked window `256`, stream idle `60s`, `MaxConcurrentPipesPerCredential = 4`, blob up/download deadlines, issuance leaky-bucket budgets (`GetUploadForm` burst `16`/refill `1/min`; `GetTransferRelayCredential` burst `2`/refill `1/5min`). Kestrel/H2 flood limits go on `TransportLimits` (`Percolator.Relay`) + `PeerTransportServerOptions` (`Percolator.Infrastructure`) per `DEC-RELAY-TRANSPORTLIMITS-VO` — **not** on Domain `RelayHostingPolicy`. Degenerate-secret gate VO (shared by drain/delivery tokens). |
| **W2 — Ports & Infra stores** | RH-003, RH-004, RH-201, RH-203, RH-206, RH-210/211, RH-213, RH-401, RH-601, RH-107/108 | `IPreAuthRateLimiter` injectable service: Tier-2 ephemeral HMAC-blinded-IP leaky buckets + pre-DB auth-failure bucket + optional short-TTL `(account, SHA-256(drainToken))` auth cache invalidated on unlink/rotate/delete — consumed by **both** the gRPC interceptor (unary RPCs) **and** `ConnectMailboxStream`/`AuthenticateDeviceAsync` (stream first-frame auth, so drain-token floods can't bypass it); bounded/evicting `InMemoryAuthenticatedMemberRateLimiter`; Tier-1 destination-account inbound byte bucket (`INBOUND_MESSAGE_BYTES` analogue) + `(caller→target)` `PRE_KEYS` bucket (6 burst / 10m refill); **one schema pass across both persistence providers** (`DEC-BIFURCATED-PERSISTENCE-PROVIDERS`): `DeliveryToken` SHA-256 at rest **and** `identity_key` persisted on `relay_mailbox_capabilities` at first claim (RH-203 pinning needs it — Postgres + Sqlite together); `RelayEphemeralTokenStore` keyed by `SHA-256(token)` (`Bytes32Key`) across `_uploadTokens`/`_transferCredentials`/`_provisioningCodes` — **entries stay 100% free of `OwnerIdentityId`** (privacy: anonymous upload/transfer tokens must never link `blob_id`/`blinded_locator`/`rendezvous_token` to an account in RAM, `IU-METADATA-MINIMIZATION`); farming is bounded on the authenticated **issuance** RPCs instead via per-account leaky buckets (`GetUploadForm` burst `16`/refill `1/min`; `GetTransferRelayCredential` burst `2`/refill `1/5min` — bounds multi-credential `OpenPipe` bypass, see RH-211) + `max_bytes` bound (`1..100 MiB`) at issuance (RH-210); `InMemorySwarmTrackerRegistry` `SHA-256(peer_key)` binding + Announce-reject-on-mismatch (closes hijack); `InMemoryMailboxNotificationBroker` single-consumer displacement + subscriber cleanup; blob upload total-duration deadline + download stream/egress caps; STUN global pps cap + blinded slot table. |
| **W3 — Endpoint & transport wiring** | RH-001–005, RH-010, RH-101–105, RH-107/108, RH-201, RH-204, RH-210–216, RH-302, RH-501 | `ServeBindEndpoint` 5100–5199 + SAN IP-strip (`TransportCertificateSanBuilder`); `TransportLimits`/`PeerTransportServerOptions` flood limits (RH-002); `LinkDevice` remove unauth-keying + `MaxDevicesPerAccount` + degenerate gate (RH-213); primary-device enforcement `UnlinkDevice`/`DeleteAccount` + stream revocation + moderation-row purge (RH-214/216); `RegisterMailbox` ACI-claim rules (RH-203; `identity_key` schema lands in W2); `PLAINTEXT_CONTENT` reject (RH-101); MRM recipient-count ceiling + parser hardening (RH-102); `upload_token` consume-before-`write_token` ordering audit (RH-105); `FetchPreKeyBundleAnonymous` check-order fix + `SendMultiRecipientMessage`/`EnqueueMailbox` oracle matrix (RH-103/005); `PublishPreKeyBundle` batch-verify CPU ceiling verification (RH-204); `CommitRosterMutation` role-authorization/epoch audit (RH-302); `GetUploadForm` `max_bytes` bound + issuance-bucket wiring (RH-210); `GetTransferRelayCredential` issuance bucket (RH-211); `GetDeviceProvisioningCode` `DeviceId.Primary` gate (RH-212); stream displacement + `sentQueueIds` bound + broker disconnect-on-revoke (RH-201); `Percolator.*` clamp + identifier scrub (RH-010); `IPreAuthRateLimiter` wired via interceptor (unary) **and** inside `ConnectMailboxStream`/`AuthenticateDeviceAsync` (streaming first-frame); **`UploadBlindBlob`: move `.percolator-part` creation after `upload_token` validation** (RH-108); `OpenPipe` verification + `MaxConcurrentPipesPerCredential` enforcement (RH-501). |
| **W4 — Consumers & harnesses** | RH-001, RH-402 | `GrpcSwarmTrackerClient` `peer_key` derivation (`HMAC-SHA256(ephemeralInstanceSeed, swarmRendezvousId ‖ ephemeralPeerId)`, zeroized on dispose); `Unregister` drops `relay_transfer_credential` entirely (eliminates pre-teardown `GetTransferRelayCredential` calls); fix `ResolveTransferCredentialAsync` `FirstOrDefault` cross-persona leak + match `RelayEndpoint`; `IDistributedTrackerPort` signature + FileTransfer callers; **test harnesses bind inside `PortRange.DefaultDynamicRange`** (`TestRelayServer`, `HandshakeServiceTests`, Simulator — see RH-001). |
| **W5 — Verify + docs** | all P0 (incl. RH-006, RH-009) | Full suite + flood tests (STUN pps, blinded-IP buckets, stream displacement, pre-DB flood); **audit+disposition of remaining P0s**: RH-006 registration-moderation flood bounds, RH-009 secrets/zeroization audit; every ticket gets a closed or accepted-risk disposition; `RiskRegister`/`DecisionRegister` feedback. |

**Wave-3 file-disjoint groups** (parallel worktrees optional — serial default):
- `wt-tracker-peerkey` — `file_transfer_tracker.proto`, `ExchangeSwarmTrackerEndpoint`, `InMemorySwarmTrackerRegistry`, `GrpcSwarmTrackerClient` (+W4 spillover)
- `wt-authed-mailbox` — `AuthenticatedRelayEndpoint`, `InMemoryMailboxNotificationBroker`, capability store (all RH-201/213/214/216 edits — one group)
- `wt-unauth-ingress` — `UnauthenticatedDeliveryEndpoint` (RH-101/103/105/107/108)
- `wt-transport-edge` — `KestrelPeerTransportServer`, `PeerTransportServerOptions`, `ServeBindEndpoint`, `UdpStunResponderService`, `TransportCertificateSanBuilder`

Constraint: every edit to a given endpoint file stays in one group.

**Landed commits:** `150b101c` W1 QMS registers · `8349cc8e` W1 (strict port range, policy/transport-limit fields, `ClientBearerSecret`, fixture remap) · `6b98ca8b` W2 (SHA-256-keyed token store, `peer_key` binding, broker displacement, STUN slot table) · `e9e66860` W2 (schema pass: `delivery_token` digests + `identity_key` pinning both providers + Postgres migration, `peer_key`/`Unregister` consumers) · `8cfe52ae` W2 (`IPreAuthRateLimiter` + bounded cost-bucket member limiter) · `379c4a46` W3 (interceptor, auth-failure bucket, Tier-1 byte buckets, oracle fixes, primary-device gates, stream/blob deadlines, pipe cap, SAN strip, log scrub). W4 verified as landed in `6b98ca8b`/`e9e66860` (peer_key derivation, Unregister credential drop, endpoint-matched credential resolution, in-range harness binds). W5: full suite green (3 pre-existing failures documented: `GetAllTransfersAsync_...`, `TransportStore_CrudAndCandidateOverwrite_...`, `KestrelPeerTransportServer_AcceptsClientConnectionOverTofuTls13` — known Linux failure); RH-006/RH-009 audits recorded below. Per-ticket implementation notes + concerns are appended under each `### RH-*` heading.

## Global findings already confirmed (fold into the tickets below)

- `IAuthenticatedMemberRateLimiter` ~~is applied on 3 of 30 RPCs only~~ — **phase 2:** now
  covers every drain-token-authenticated RPC. **Phase 3 DECIDED (RH-003):** two-tier
  Signal-mirrored model — destination-account buckets on sealed-sender endpoints,
  HMAC-blinded-IP leaky buckets on capability-less pre-auth surfaces + pre-DB
  auth-failure gating.
- ~~`AnonymousGroupRelayEndpoint` never calls `IsFeatureEnabled`~~ — **phase 2 FIXED:**
  all 3 group RPCs gated on `RelayFeatureFlags.Groups`.
- ~~`SwarmUnregisterRequestProto` carries no credential~~ — **phase 2** added
  `relay_transfer_credential`; **phase 3 DECIDED (RH-402):** replace with client-derived
  BitTorrent `peer_key` on `Announce`+`Unregister` (drops the credential RPC on teardown
  and closes peer-ownership griefing).
- ~~`StatusCode.Internal` responses echo `ex.GetType().Name`/`ex.Message`~~ — **phase 2
  FIXED:** exception details no longer cross the wire; `Internal` carries stable
  `Error.Code` tokens only.
- `envelope_type = 2` (`PLAINTEXT_CONTENT`) is accepted into mailbox storage — **phase 3 DECIDED:** reject `envelope_type = 2` on anonymous `EnqueueMailbox`; accept only `envelope_type = 1` (`UNIDENTIFIED_SENDER`, matching `Signal-Server` `MessagesAnonymousGrpcService` and `SYS-BLINDED-RELAY-ENVELOPES`).
- Drain tokens are **client-chosen** 32-byte values in `RegisterMailbox`/`LinkDevice` —
  **phase 3 DECIDED:** keep client-chosen (Signal parity), enforce degenerate/low-entropy rejection gate on `drain_token` (32B) and `delivery_token` (16B); evaluate SHA-256 hashing `DeliveryToken` at rest in Postgres (`DrainToken` is already SHA-256 hashed, `DeliveryToken` is currently plaintext `bytea`).
- **Active QMS privacy leak found (RH-010, upgraded to `P0`):** `AddPrivacyClampedLogging` clamps `Microsoft.*` and `Grpc` to `Warning` but leaves `Percolator.*` at `Information`, so `AuthenticatedRelayEndpoint.ConnectMailboxStream` (`L428`) logs `{OwnerId}` and `{DeviceId}` in production on every stream close (`IU-METADATA-MINIMIZATION`, `INV-RELAY-PRIVACY-CLAMP`, `DEC-RELAY-INMEMORY-ONLY-TELEMETRY`).
- ~~`AnonymousGroupRelayEndpoint.MutationLocks` is a static `Dictionary<ChannelId, RefCountedLock>`
  — verify lock entries are reclaimed, else per-group memory growth is unbounded.~~ (Verified refcount-reclaimed at 0 in phase 2.)

---

## A. Platform & cross-cutting tickets

### RH-001 — Transport exposure boundary & canonical port enforcement — `P0`
- **Surface:** `KestrelPeerTransportServer` listener; `ServeBindEndpoint`; `ServeEnvBinder` (`TRANSPORT__PORT`, `TRANSPORT__BINDADDRESS`, default `0.0.0.0`); Domain `RelayEndpoint`; `RelayEndpointFallback`; `TransportCertificateSanBuilder`.
- **Phase 3 DECIDED (end-to-end `5100–5199` enforcement + QMS update):**
  1. Both `ServeBindEndpoint.Parse` (dedicated relay) **and** client/domain `RelayEndpoint` (`Create`, `FromHostAndPort`, `RelayEndpointFallback.Canonical` currently `5000`) **must enforce the authoritative Percolator port range `5100–5199`** (`PortRange.DefaultDynamicRange`).
  2. **QMS update:** Expand `DEC-CANONICAL-PORT-RANGE` in `source/DecisionRegister.md` from *"exclusively for Self-Hosted Exchange listeners"* to all Percolator relay listeners (`Percolator.Relay` + self-hosted Exchanges) and client `RelayEndpoint` validation.
  3. Update affected test fixtures (`ServeBindEndpointTests`, `ServeEnvBinderTests`, `ServeCompositionTests`, `HandshakeServiceTests`, `RelayEndpointTests`) to use ports in `5100–5199`.
  4. **Test-harness impact (required):** tightening domain `RelayEndpoint` to `5100–5199` breaks any harness that binds Kestrel on ephemeral port 0 (OS assigns e.g. 40000+) then constructs a `RelayEndpoint` from the bound port (`TestRelayServer`, `HandshakeServiceTests`, Simulator `SimulatedRelayHost`, integration fixtures). Test servers **must bind via `PortRange.DefaultDynamicRange`** — allocate a free port inside `5100–5199` (probe-bind then release, or retry-bind within the range) so tests exercise the real production constraint rather than bypassing it.
- **Deep dive:** Ephemeral self-signed cert means the only channel authentication is client-side TOFU via `GetRelayIdentity` PoP — verify no code path downgrades TLS, allows HTTP/1.1, or serves gRPC over cleartext. Confirm no gRPC reflection, no `MapGet`/static files, no health HTTP endpoint is mapped into this WebApplication. **Audit catch:** `TransportCertificateSanBuilder` adds all local NIC unicast IPs as X.509 SAN entries on the self-signed cert, leaking internal container/LAN interface IPs to any TLS client — strip non-loopback/internal NIC enumeration on internet-facing relay certs.
- **Security review:** TLS 1.3 only (`SslProtocols.Tls13`) — verify cipher/ALPN surface; cert lifetime/rotation semantics of `ITransportCertificateProvider`; what happens if preferred port collides.
- **Performance review:** connection-per-IP tracking absent; slow-TLS-handshake cost (`HttpsConnectionAdapterOptions.HandshakeTimeout`); confirm `MaxConcurrentConnections` enforcement is pre-request.
- **Done when:** `5100–5199` enforced in both `ServeBindEndpoint` and `RelayEndpoint` + `DEC-CANONICAL-PORT-RANGE` updated; SAN IP leak closed; TLS surface documented; probe results recorded.
- **Phase 3 (W1) — implemented:** `RelayEndpoint` now rejects explicit ports outside `5100–5199` on all three `Create` paths (URI, bracketed IPv6, `host:port`) and `FromHostAndPort` (`NON_CANONICAL_RELAY_PORT` / `ArgumentOutOfRangeException`); `RelayEndpointFallback.Canonical` → `127.0.0.1:5100`; `ServeBindEndpoint` rejects out-of-range bind ports; `TestRelayServer` + `RelayExecutableLifecycleIntegrationTests` bind inside `5100–5199` via a process-wide `PortReservationService` allocator (W4 harness item pulled forward — required to keep suites green); ~30 test fixtures remapped into the canonical range.
- **Concerns:** (a) `TrustedEndpointValidator` test `Validate_TrustedHttpsRelayOnPort443` was replaced with a no-match assertion — `https://` URIs on the implicit default port (443) can now *never* match a trusted relay since `RelayEndpoint` cannot express them; portless `https://` pipe/rendezvous URIs also throw `ArgumentOutOfRangeException` inside `FileTransferActionHandler.AcquireAnnounceCredentialAsync`/`TransferSessionRuntime.RelayEndpointFromEndpointUri` instead of returning a clean `DomainError` — W3/W4 should wrap that coercion. (b) Rehydrating pre-hardening persisted endpoints with out-of-range ports now fails on load — acceptable under the no-users/no-migrations policy. (c) SAN IP-strip (`TransportCertificateSanBuilder`) + TLS surface doc remain open for W3 `wt-transport-edge`.
- **Phase 3 (W3) — implemented:** SAN IP-address entries stripped for the relay composition (`includeIpAddresses=false` through the SAN builder to `PeerCertificateProvider`); hostname/DNS SANs retained. `TransportLimits` flood fields (RH-002) verified wired end-to-end: `PERCOLATOR_LIMITS__*` env → `ServeEnvBinder` → `ServeComposition.ApplyTransportLimits` → `KestrelPeerTransportServer.ApplyTransportLimits`/`ApplyGrpcLimits`.

### RH-002 — HTTP/2 & Kestrel flood hardening — `P0`
- **Surface:** Kestrel HTTP/2 layer under all 30 RPCs; H-1 limits bound via `LIMITS__*`.
- **Deep dive:** Enumerate HTTP/2 flood classes against current limits: CONTINUATION/header floods, RST_STREAM floods, PING floods, SETTINGS floods, WINDOW_UPDATE/flow-control stalls, PRIORITY/dependency attacks, and `MaxStreamsPerConnection` churn. Defaults ship 2048 conns / 256 streams — recompute memory per connection and worst-case footprint vs `DOTNET_GCHeapHardLimit` (384 MiB).
- **Security review:** request/header timeouts (Kestrel `RequestHeadersTimeout`, `KeepAliveTimeout`), `MaxRequestHeaderCount/Size`, TLS handshake timeout; confirm `KeepAlivePingDelay/Timeout` actually terminate dead peers.
- **Performance review:** per-stream/per-connection allocation cost; half-open stream accounting; GOAWAY/drain behavior under churn.
- **Done when:** flood test results + tuned limits documented; no unbounded resource per remote input.
- **Phase 3 (W1) — implemented:** flood-limit *fields* added across the chain — `PeerTransportServerOptions` (`RequestHeadersTimeout`, `KeepAliveTimeout`, `MaxRequestHeaderCount`, `MaxRequestHeadersTotalSize`), `TransportLimits` VO + validation, `PERCOLATOR_RELAY__LIMITS__*` env keys, `ServeComposition.ApplyTransportLimits` unpack, `KestrelPeerTransportServer.ApplyTransportLimits` → `KestrelServerLimits`.
- **Concerns:** all four fields ship unset (framework defaults) until operator-configured — the *tuned values* and flood-test evidence are still open (W3 `wt-transport-edge`); `MinRequestBodyDataRate` deliberately omitted (HTTP/1.x-only knob, useless against H2 streams — H2 slow-read is bounded by flow-control windows + stream idle timeouts instead).
- **Phase 3 (W3) — verified:** `MaxConcurrentConnections`, `MaxStreamsPerConnection`, `KeepAlivePingMinInterval`, `MaxRequestHeaderSize` fields land on `TransportLimits`/`PeerTransportServerOptions` (W1) and are applied in `KestrelPeerTransportServer.ApplyTransportLimits`/`ApplyGrpcLimits`; env-bindable via `PERCOLATOR_LIMITS__*`.

### RH-003 — Pre-auth & destination-scoped rate limiting (QMS & Signal alignment) — `P0`
- **Surface:** all RPCs across `UnauthenticatedDeliveryService`, `AuthenticatedRelayService`, `AnonymousGroupRelayService`, `SwarmTrackerService`, and `TransferPipeService`.
- **Phase 3 DECIDED (Signal-mirrored two-tier architecture + QMS update):**
  1. **Tier 1 — Capability-gated sealed-sender endpoints (`EnqueueMailbox`, `SendMultiRecipientMessage`, `FetchPreKeyBundleAnonymous`):** **Zero per-sender-IP rate limiting** (matching `Signal-Server` `MessagesAnonymousGrpcService` & `KeysAnonymousGrpcService`). Gate via UAK/`GroupSendFullToken` verification + **destination-account inbound byte/rate leaky buckets** (cf. Signal `INBOUND_MESSAGE_BYTES`: 128 MiB bucket, ~2 MiB/s leak keyed on `targetIdentityId`) + pod-wide concurrent-call limiter (`ConcurrentCallLimitingInterceptor` analogue).
  2. **Tier 2 — Capability-less pre-auth surfaces (`GetRelayIdentity`, `RegisterMailbox`, `LinkDevice`, `GetProfile`, `DownloadBlindBlob`, `AnonymousGroupRelayService` zk-proof verify, UDP STUN, and pre-DB invalid-token floods):** **Ephemeral Blinded-IP Leaky Buckets** mirroring Signal's `LeakyBucketRateLimiter` (`validate_rate_limit.lua`) + `RegistrationServiceClient` HMAC IP blinding:
     - Key buckets by `HMAC-SHA256(rotatingInMemorySalt, remoteIpBytes)` (zero raw `IPAddress` instances stored in RAM, never logged, metrics emit aggregate `RateLimitedDropCount` only).
     - Dynamic replenishment-time expiry (`ttl = ceil(tokensUsed / refillRate)` — full/idle buckets self-expire in milliseconds to seconds; bounded max capacity with LRU/clock-hand eviction instead of `Clear()`).
  3. **Phase 2 regressions to fix immediately:**
     - Remove unauthenticated `request.OwnerIdentityId` keying from `LinkDevice` in `InMemoryAuthenticatedMemberRateLimiter` (closes unbounded heap OOM + 2 req/s victim lockout), and add bounded capacity + dynamic replenishment expiry to `InMemoryAuthenticatedMemberRateLimiter`.
     - Gate pre-DB invalid-token floods before `AuthenticateDeviceAsync` checks out one of the 20 Npgsql connections (`SYS-PRE-CRYPTO-INGRESS-PROTECTION`). **Mechanism (decided):** (a) a Tier-2 HMAC-blinded-IP **auth-failure bucket** — track failed `AuthenticateDeviceAsync` outcomes per `HMAC-SHA256(rotatingBootSalt, remoteIp)` and reject IPs accumulating failures *before* the Postgres call (no targeted-victim lockout since the key is blinded-IP, not account); and/or (b) a short-TTL in-memory auth cache keyed `(owner_identity_id, SHA-256(drain_token))` hit-checked before Postgres, positively invalidated on `UnlinkDevice`/`DeleteAccount`/`RegisterMailbox` rotation so revocation latency stays ~0.
     - Keep hot-path rejections exception-free (`SYS-RESULT-DRIVEN-INGRESS`, `DEC-RESULT-ORIENTED-HOTPATH`).
  4. **QMS update:** Update `SYS-PRE-CRYPTO-INGRESS-PROTECTION` (`source/SystemRequirements.md`) and record `DEC-SIGNAL-PARITY-RATE-LIMITING` (`source/DecisionRegister.md`) codifying the two-tier destination-bucket vs ephemeral-blinded-IP leaky-bucket design.
- **Done when:** two-tier Signal-mirrored limiters + QMS updates landed; `LinkDevice` OOM/lockout fixed; Postgres pool protected pre-DB; every RPC has a tested pre-auth cost ceiling.
- **Phase 3 (W2) — implemented:** `IPreAuthRateLimiter` port (`Percolator.Domain/Delivery/Ports`) + `InMemoryPreAuthRateLimiter` — fixed-size slot tables keyed by `HMAC-SHA256(rotatingSalt, ipBytes)` (zero raw `IPAddress` in RAM; salt rotates hourly so all buckets self-expire without pruning); token-bucket ingress (`TryConsume`), separate auth-failure window table (`IsAuthThrottled`/`RecordAuthFailure` — the pre-DB gate for invalid-token floods), `IngressDropCount`/`AuthThrottleCount` counters only. `InMemoryAuthenticatedMemberRateLimiter` rewritten as leaky buckets with `MaxTrackedKeys = 100_000` bound (stale-first then LRU eviction — closes the RH-213 unbounded-map OOM) and a `cost` param enabling byte-budgeted operations (`EnqueueMailbox`/`SendMultiRecipientMessage` inbound-bytes bucket and `(caller→target)` PRE_KEYS bucket share the implementation via distinct option instances + operation-key encoding, e.g. `"inbound.bytes"`, `"prekey.fetch:{targetId}"`).
- **Concerns:** auth-failure and ingress tables are probabilistically collision-prone (8192 slots keyed by 64-bit blind — colliding unrelated sources share a bucket under extreme spoofed-source floods; accepted as defense-in-depth since global behavior degrades to blanket throttling rather than memory growth). Salt rotation bursts are deliberate but mean a flooded source's bucket resets hourly — a patient attacker gets a fresh allowance each rotation epoch (bounded by design; documented here rather than hidden). Optional (b) short-TTL auth-digest cache not yet built — the failure bucket alone protects the pool; evaluate necessity after W3 wiring. Tier-1 byte-budget numbers (INBOUND_MESSAGE_BYTES analogue) need policy values in W3 wiring.
- **Phase 3 (W3) — implemented:** `PreAuthIngressInterceptor` (`Percolator.Infrastructure/Transport/`) registered on the gRPC server applies ingress `TryConsume` per remote IP on every unary call; `IPreAuthRateLimiter` bridged into the inner WebApplication DI (`TryAddSingleton` in `RelayServerServiceCollectionExtensions` + `SqliteServiceCollectionExtensions`). `IsAuthThrottled`/`RecordAuthFailure` wired into `AuthenticateDeviceAsync` (pre-DB gate on drain-token floods), `ConnectMailboxStream` first-frame auth, and all anonymous token paths (`EnqueueMailbox` delivery_token+GSE, `SendMultiRecipientMessage` GroupSendFullToken, `FetchPreKeyBundleAnonymous` both auths). Tier-1 destination byte bucket: `RelayHostingPolicy.MaxInboundEnvelopeBytesPerMinute` (default 16 MiB/min) — dedicated `InMemoryAuthenticatedMemberRateLimiter` instance in `UnauthenticatedDeliveryEndpoint` charging per-destination ciphertext bytes on `EnqueueMailbox` + per-recipient bytes on `SendMultiRecipientMessage`. **Concerns:** in-proc `ServerCallContext`s resolve remoteIp=null — null keys share a single bucket (test-visible only). The auth-failure window is per blinded-IP, so NATed peers share fate by design.

### RH-004 — Bearer credential model review (drain token / UAK / tokens) — `P0`
- **Surface:** every drain-token-authenticated RPC; `RegisterMailbox`, `LinkDevice`; `PostgresRelayMailboxCapabilityStore`; `RelayEphemeralTokenStore`.
- **Phase 3 DECIDED:** Keep client-chosen `drain_token` (32B) and `delivery_token` (16B) (matching `Signal-Server` client-chosen device auth passwords), and enforce a **server-side degenerate/low-entropy rejection gate** on `RegisterMailbox` and `LinkDevice` (reject all-zero, constant-byte, and trivially low distinct-byte-count values).
- **Deep dive (audit findings):**
  - `DrainToken` is already stored as `SHA-256` digest and verified via `CryptographicOperations.FixedTimeEquals` in `PostgresRelayMailboxCapabilityStore` (`DEC-RELAY-DRAIN-TOKEN-DIGEST`).
  - **Gap found:** `DeliveryToken` (16B Account UAK) is currently stored as **raw plaintext `bytea`** in `relay_mailbox_capabilities.delivery_token` and `relay_mailbox_authorized_tokens.delivery_token` — a read-only DB dump leaks every user's UAK (enabling mailbox spam + PQOPK pool draining). Store `SHA-256(delivery_token)` digests instead (secondary-device copy in `LinkDeviceAsync` still works identically on digests), and eliminate the DB-query timing delta between active column match and 10-slot rotation-ring lookup.
  - **Gap found:** `RelayEphemeralTokenStore` (`TryConsumeUploadFormToken`, `ValidateTransferCredential`, `TryConsumeDeviceProvisioningCode`) uses non-constant-time `Dictionary<string, ...>(StringComparer.Ordinal)` lookups over hex strings — harden or key by `SHA-256` digest so string comparison leaks nothing about stored bearer tokens.
- **Performance review:** token verification is a DB hit per call — protect the 20-connection pool against invalid-token floods (see RH-003).
- **Done when:** degenerate-token gate enforced; `DeliveryToken` hashed at rest; constant-time verification audited across Postgres + `RelayEphemeralTokenStore`; token theft blast radius documented.
- **Phase 3 (W1) — implemented:** `ClientBearerSecret` gate VO created (`Percolator.Domain/Delivery/ValueObjects/`): ≥16 bytes, ≥8 distinct byte values, constant-time `Matches`, rejects all-zero/constant-byte/low-entropy secrets.
- **Phase 3 (W2) — implemented:** `DeliveryToken` now persists as `SHA-256` digest at rest in both providers — `relay_mailbox_capabilities.delivery_token` and the `relay_mailbox_authorized_tokens` ring store digests (`SqliteRelayMailboxCapabilityStore` + `PostgresRelayMailboxCapabilityStore`); `VerifyUakAgainstCapabilityAsync` compares `SHA-256(presented)` against stored digests with a legacy 16-byte raw-compare fallback so existing deployments keep working until rotation. `LinkDeviceAsync` propagates the stored digest and the pinned `identity_key` to the new device row. `RelayEphemeralTokenStore` is SHA-256-keyed (see RH-210 notes).
- **Concerns:** the legacy-accept path keeps raw-token *verification* working but does not migrate stored rows — raw 16B values remain in `delivery_token` columns until each account next registers/rotates; a lazy re-hash on successful verify was considered and rejected (write-on-read on the hot verify path). `string`-keyed timing is eliminated everywhere; digest-vs-ring lookup ordering still leaks which slot matched (within `FixedTimeEquals` loops, bounded at 11 comparisons per verify). Degenerate gate still lands W3.

### RH-005 — Error hygiene, oracles & information leakage — `P0`
- **Surface:** all RpcException paths.
- **Phase 2 FIXED (exception hygiene):** `Internal` catch-alls and MRM parse failures no longer leak exception types/messages across the wire.
- **Phase 3 DECIDED (Signal-Server oracle parity):**
  1. **UAK-authenticated anonymous endpoints (`EnqueueMailbox` & `FetchPreKeyBundleAnonymous` with `delivery_token`):** Must collapse missing target account, missing target device, and invalid `delivery_token` into uniform `StatusCode.PermissionDenied` (matching Signal `OptionalAccess.verify`, `KeysAnonymousGrpcService`, and `MessagesAnonymousGrpcService` `FailedUnidentifiedAuthorization`). **Bug to fix:** `FetchPreKeyBundleAnonymous` (`UnauthenticatedDeliveryEndpoint.cs:L376–383`) currently returns `StatusCode.NotFound` when `device_id` is omitted *before* checking `delivery_token` — free unauthenticated ACI-existence oracle.
  2. **`GroupSendFullToken`-authenticated endpoints (`EnqueueMailbox`, `SendMultiRecipientMessage`, `FetchPreKeyBundleAnonymous` with `group_send_token`):** Verify `GroupSendFullToken` cryptographically against `ServerSecretParams` + target ACIs + expiry **first**. Invalid token → `StatusCode.PermissionDenied`. Valid token → `StatusCode.NotFound`, `unregistered_recipient_ids`, and `MismatchedDevices` (`missing`, `extra`, `stale`) are intentionally permitted (Signal parity: valid server-signed GSE already proves group co-membership).
  3. **Drain-token authenticated endpoints (`FetchPreKeyBundle`, `SendInitialHandshake`):** `NotFound` and `MismatchedDevices` are permitted *after* caller auth + tight `(caller, target)` rate limit.
- **Performance review:** expected rejections (bad tokens, malformed MRM payloads in `UnauthenticatedDeliveryEndpoint.cs:L228–234`) must follow `SYS-RESULT-DRIVEN-INGRESS` / `DEC-RESULT-ORIENTED-HOTPATH` without hot-path exception throwing where avoidable.
- **Done when:** `FetchPreKeyBundleAnonymous` pre-auth `NotFound` oracle closed; all anonymous UAK paths verified indistinguishable on missing-vs-unauthorized; oracle matrix documented.
- **Phase 3 (W3) — implemented:** `FetchPreKeyBundleAnonymous` rewritten — `ResolveFetchTargetAsync` helper resolves account+device without leaking existence; UAK path collapses missing-account/missing-device/bad-UAK into uniform `PermissionDenied` (Signal `OptionalAccess` parity); `GroupSendFullToken` verified cryptographically before `NotFound` is allowed (see RH-103).

### RH-006 — Registration & moderation pipeline — `P0`
- **Surface:** `REGISTRATIONSTRATEGY` (`ApprovalRequired` default), pending cap 1000 / TTL 7d, `admin registrations` CLI, `RelayPendingRegistrationPruner`.
- **Deep dive:** Attack = pending-registration flood to hit `MaxPendingRegistrations` and DoS legitimate onboarding; churn under the 7-day TTL; ACI squatting; sybil registrations to grow DB. Verify `Open` strategy bounds, `Closed` semantics, `AutoApproveLocalhost` can't be spoofed, and that `admin` verb truly binds no sockets and can't be reached remotely.
- **Security review:** PoP verification before any persistence; pending-row data minimization; blocked-decision persistence; moderation audit trail.
- **Performance review:** approval queue scan cost; pruner batching; DB index on pending lookups.
- **Done when:** flood test shows bounded DB growth + zero legitimate-tenant starvation beyond documented cap.
- **Phase 3 (W5) — audited:** flood containment holds end-to-end — `RegisterMailbox` verifies the Account-IK Ed25519 PoP **before** any pending-row persistence (bad-PoP floods die pre-DB); `ApprovalRequired` path enforces `MaxPendingRegistrations`=1000 only on brand-new rows (re-requests hit the upsert conflict path, no quota churn); Rejected/Blocked applicants get `httpContext.Abort()` + empty `Unavailable` (no moderation-state oracle); `AutoApproveLocalhost` requires `IPAddress.IsLoopback(remoteIp)` **and** `_localAssociationRepo.IsAuthorizedAsync(ownerIdentityId)` — not remotely spoofable; 7-day `PendingRegistrationTtl` pruner bounds long-tail growth; the W3 ingress limiter additionally throttles per blinded-IP. DB growth bounded by cap+TTL; legit tenants starve only at documented cap.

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
- **Phase 3 (W5) — audited:** `RelaySecretGenerator` writes secrets `0600`→`0400` on the open handle (no world-readable window); `SecretFileReader` refuses `mode & 0o077 != 0` mounts; `RelaySecretsOptions.Validate` fails closed at startup — eagerly decodes every mounted secret and verifies `SigningPublicKeyFile` derives to `ExpectedRelayIdentityId`. Zeroization coverage: 63 `ZeroMemory` sites; `ConfigFileRelaySigningKeyProvider`/`ConfigFileRelayServerSecretParamsProvider` zero key bytes post-load; `AuthenticateDeviceAsync` zeroes `rawDrainToken`; `GrpcSwarmTrackerClient` zeroes `peerKey` after announce/unregister. **Residual concerns (documented, not blocking):** (a) `GetSigningPrivateKeyAsync` hands each caller a fresh `EphemeralPrivateKey` copy — consumer-side zeroization is per-callsite; (b) Ed25519 rotation runbook + zkgroup `server_secret_params` compromise blast-radius doc remain as deployment runbook items, not code changes.

### RH-010 — Logging, telemetry & privacy clamp — `P0` (upgraded from `P1` — active QMS violation)
- **Surface:** `AddPrivacyClampedLogging` on both hosts (`PrivacyClampedLoggingExtensions.cs`); `AuthenticatedRelayEndpoint`; `InMemoryMailboxNotificationBroker`; `RelayOpsSummaryLogger` (60s aggregate counters); `RelayOpsSnapshotProvider`.
- **Confirmed P0 violation:** `PrivacyClampedLoggingExtensions.AddPrivacyClampedLogging` only sets `LogLevel.Warning` on `Microsoft.AspNetCore*`, `Grpc`, and `Microsoft.EntityFrameworkCore` — `Percolator.*` remains at `LogLevel.Information`! As a result, `AuthenticatedRelayEndpoint.ConnectMailboxStream` (`L428`) logs `"Mailbox stream for owner {OwnerId} device {DeviceId} ending..."` at `LogInformation` in production, writing user `PublicIdentityId`s, `DeviceId`s, and session disconnect timestamps to stdout/logs (violating `IU-METADATA-MINIMIZATION`, `INV-RELAY-PRIVACY-CLAMP`, and `DEC-RELAY-INMEMORY-ONLY-TELEMETRY`). Additionally, `LogDebug` statements in `AuthenticatedRelayEndpoint.cs` (`L351`, `L378`) and `InMemoryMailboxNotificationBroker.cs` (`L48`, `L71–74` which dumps *all* connected `OwnerIdentityId/DeviceId` pairs, and `L93`) include per-user/per-envelope identifiers.
- **Deep dive:** Clamp `Percolator.*` (excluding `RelayOpsSummaryLogger`'s aggregate summary) to `Warning` **and** delete/scrub all identifier-bearing (`ACI`, `DeviceId`, `QueueId`, `drain_token`, `blob_id`, `peer_id`, `IP`) log calls across relay endpoints/brokers so lowering log verbosity can never leak user metadata.
- **Security review:** what a compromised log pipeline reveals; strict compliance with `IU-METADATA-MINIMIZATION` & `DEC-RELAY-INMEMORY-ONLY-TELEMETRY`.
- **Performance review:** zero per-request/per-stream string formatting or logging allocations.
- **Done when:** `Percolator.*` clamped + all identifier-bearing log calls removed; test verifies zero identifier emissions across connect/enqueue/drain/disconnect lifecycle.
- **Phase 3 (W3) — implemented:** `AuthenticatedRelayEndpoint` mailbox-stream logging scrubbed — no account/device identifiers in log statements; counters retained for operability. `Percolator.*` Warning floor already present in serve composition.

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
- **Phase 3 DECIDED:**
  1. **Reject `envelope_type = 2` (`PLAINTEXT_CONTENT`):** Accept only `envelope_type = 1` (`UNIDENTIFIED_SENDER`, default when `0`), matching `Signal-Server` `MessagesAnonymousGrpcService` and `SYS-BLINDED-RELAY-ENVELOPES`.
  2. **Rate limiting (`RH-003`):** Zero per-sender-IP rate limit; enforce destination-account inbound byte leaky bucket (`INBOUND_MESSAGE_BYTES` analogue keyed on `targetIdentityId`) + pod-wide concurrency cap.
  3. **Error oracle (`RH-005`):** Collapse missing target account/device + invalid `delivery_token` into uniform `StatusCode.PermissionDenied`; allow `MismatchedDevices` only after valid UAK or verified `GroupSendFullToken`.
- **Deep dive:** Spam/abuse vector — anyone holding a target's UAK can flood their mailbox up to `MaxMailboxBytes` (64 MiB) × mailbox TTL (14d). Token-guess flood at line rate (16B token = infeasible brute force, but verify constant-time compare + DB lookup cost per guess). `device_envelopes` map lets one call write many envelopes — fan-out amplification vs per-call quota accounting (verify each device's size counts). `ephemeral`/`urgent` flags — do they alter storage/priority paths abusably?
- **Security review:** mismatched-device oracle gated behind valid auth; plaintext envelope rejected; token invalid-vs-unknown indistinguishability.
- **Performance review:** payload size ceiling vs 4 MiB gRPC max; per-envelope DB write cost under flood; mailbox quota check ordering vs parsing cost.
- **Phase 3 (W3) — implemented:** `envelope_type` whitelist enforced — `PLAINTEXT_CONTENT` rejected with `InvalidArgument`; unknown values rejected. Pre-auth `IsAuthThrottled` gate at entry; `RecordAuthFailure` on bad `delivery_token`/`group_send_token`; Tier-1 `inbound.bytes` per-destination bucket charged on total ciphertext bytes before the DB write.

### RH-102 — `SendMultiRecipientMessage` (`SendMultiRecipientMessageRequestProto`) — `P0`
- **Auth:** `group_send_token` (serialized GroupSendFullToken) only.
- **Deep dive:** One request → N recipient writes: maximal single-RPC amplification. Deep-dive the 0x23 MRM parser for panic/OOB/CPU-bomb inputs (malformed headers, huge recipient lists, duplicate devices — duplicates checked, but at what cost?). `unregistered_recipient_ids` enumerates which ACIs are registered — **settled (RH-005):** permitted *after* `GroupSendFullToken` is cryptographically verified, since a valid server-signed token already proves group co-membership (Signal `MultiRecipientMismatchedDevices` parity); invalid token → `PermissionDenied` first. Group-send token validation cost per call (crypto verify? DB?). Expiry/ephemeral semantics same as RH-101.
- **Security review:** token scope (which group/members it authorizes); recipient-count ceiling; oracle necessity vs Signal parity.
- **Performance review:** parse+verify before or after any rate limit (none today); worst-case fanout write amplification to Postgres.
- **Phase 3 (W3) — implemented:** `RelayHostingPolicy.MaxMultiRecipientCount` (default 250, Signal parity) caps parsed recipients. Order: dedupe + ACI validation, `GroupSendFullToken` cryptographic verify, then per-destination `inbound.bytes` charge (each victim charged its own `ReceivedMessageBytes` sum). `seenAcis`/`seenPairs` dedupe + device_id/registration_id bounds (1..16383) enforced. **Concern:** recipient parse cost precedes auth — bounded by `MaxMailboxBytes` payload cap + `MaxMultiRecipientCount`; acceptable.

### RH-103 — `FetchPreKeyBundleAnonymous` (`FetchPreKeyBundleAnonymousRequestProto`) — `P0`
- **Auth:** `delivery_token` or `group_send_token`.
- **Phase 3 DECIDED (Signal parity):**
  1. **Close pre-auth `NotFound` oracle:** Currently, when `device_id` is omitted (`UnauthenticatedDeliveryEndpoint.cs:L376–383`), the handler queries `_preKeyRepository.GetAllForAccountAsync` and throws `StatusCode.NotFound` *before* checking `delivery_token` or `group_send_token`. Fix check order: for `delivery_token`, verify UAK first and collapse missing account, missing device, and bad UAK into uniform `StatusCode.PermissionDenied` (matching Signal `OptionalAccess.verify` & `KeysAnonymousGrpcService`); for `group_send_token`, verify `GroupSendFullToken` cryptographically first, then allow `NotFound` only if valid.
  2. **PQOPK pool starvation (`HAZ-PREKEY-POOL-STARVATION`):** Anonymous callers with a valid UAK or `GroupSendFullToken` can drain a victim's 100-key PQOPK pool down to last-resort PQSPK reuse — apply destination-scoped prekey-dispense rate limiting so a single UAK holder cannot instantaneously exhaust all 100 one-time keys.
- **Security review:** signed-prekey signature integrity on serve path; constant-time UAK verification even when target account is absent (dummy compare to mask DB miss timing).
- **Performance review:** DB read + atomic key-claim write per fetch; concurrency on same PQOPK row.
- **Phase 3 (W3) — implemented:** check-order rewrite per DECIDED items — `ResolveFetchTargetAsync` resolves (account, device) for both auth paths without an existence oracle; UAK path collapses all failure modes to `PermissionDenied`; GSE path permits `NotFound` only after cryptographic verification. PQOPK starvation bound: `_anonymousFetchPairLimiter` (keys `targetOwnerId` x `anon.fetch:{blindedIp8}`) enforces `PreKeyFetchBurst`/`PreKeyFetchRefillInterval` (6/10min) per (source-IP-blind, target) — a single UAK holder cannot drain the 100-key pool, and unrelated sources are unaffected. `RecordAuthFailure` on bad UAK/GSE.

### RH-104 — `GetProfile` (`ProfileFetchRequestProto`) — `P1`
- **Auth:** none — 32-byte `blinded_locator` is the sole capability.
- **Deep dive:** Fully unauthenticated read: profile-existence oracle (`found=false`), revision/expiry metadata leak to anyone holding a locator; locator-enumeration feasibility (256-bit — fine) but locator leak channels (logs? referrals?) magnify exposure. Response returns stored `expires_at_utc` — check for info leak vs uploader intent. ~~`Internal` catch-all echoes exception details~~ — **phase 2 FIXED** (RH-005); remaining: Tier-2 blinded-IP limiter for the ~40× bandwidth amplification (RH-003).
- **Security review:** timing side channel found-vs-not-found; cache semantics; metadata minimization.
- **Performance review:** DB point-lookup under flood; response fixed 1040B — bandwidth amplification ~40× request size; per-IP limiting absent.

### RH-105 — `UploadProfile` (`ProfileUploadRequestProto`) — `P0`
- **Auth:** `upload_token` (single-use, from `GetUploadForm`) + `write_token` (32B profile secret).
- **Deep dive:** Token-consume ordering: is `upload_token` consumed before or after `write_token` validation — can an attacker burn single-use tokens without owning the profile (token DoS)? Write-token brute force (constant-time compare?), revision monotonicity enforcement (replay old revision → rollback?), ~~`expires_at_utc` attacker-controlled~~ — **verified safe:** server ignores the client field and hardcodes `UtcNow.AddDays(30)` (`UnauthenticatedDeliveryEndpoint.cs` ~L546). Oversized ciphertext rejected (fixed 1040B — good). Slot-per-locator storage bound — can one account mint unbounded locators via unbounded `GetUploadForm`?
- **Security review:** revision counter/rollback semantics; expiry ceiling; token single-use atomicity (TOCTOU under concurrent uploads).
- **Performance review:** row upsert cost; expiry index for prune; storage quota accounting.
- **Phase 3 (W3) — implemented:** request-shape validation (payload size/locator shape) moved before `TryConsumeUploadFormToken` — malformed requests can no longer burn single-use upload tokens. Verified: write-token compare is constant-time; expiry still server-stamped `AddDays(30)`.

### RH-106 — `DeleteProfile` (`ProfileDeleteRequestProto`) — `P1`
- **Auth:** `write_token` only.
- **Deep dive:** Griefing delete if write_token leaks (channel: token stored where client-side?). No rate limit → token brute-force flood (constant-time compare?). Deletion auditability; does delete also purge blobs/revisions? Partial-failure semantics.
- **Security review:** same oracle questions as RH-105; delete requires only 32B bearer.
- **Performance review:** trivial — but verify no full-table scan in lookup.

### RH-107 — `DownloadBlindBlob` (`BlindBlobDownloadRequestProto`, server-streaming) — `P0`
- **Auth:** none — 32-byte `blob_id` (content hash) is the capability.
- **Phase 3 DECIDED:** bound the open read proxy — per-stream download deadline + max concurrent blob streams per blinded-IP bucket (Tier-2, RH-003), and a per-blinded-IP egress byte budget so slow-read (1 B/s) and hot-link floods can't pin file handles or exhaust egress. `blob_id` knowledge = access control is accepted-by-design (document it).
- **Deep dive:** Open read proxy: anyone with a hash streams the blob — check per-connection download caps, concurrent-stream caps, total egress accounting. Bandwidth exhaustion = direct hosting cost. Slow-read attack: client reads at 1 B/s holding streams+file handles open (HTTP/2 flow control doesn't bound server time). `NotFound` response embeds the blob id — fine, but check error-string formatting cost. Blob-integrity guarantee: does the store re-verify content hash on read (corrupt on-disk data served)? Resumability/range abuse.
- **Security review:** is blob knowledge alone intended as access control (document); enumeration impossible at 256-bit but hot-linked blob_id distribution is realistic.
- **Performance review:** chunk size, stream backpressure, disk-read throughput per stream, per-IP egress cap — none today.
- **Phase 3 (W3) — implemented:** total-duration `DownloadDeadline` + per-read idle timeout bound slow-read attacks; stream lifetime now capped independently of HTTP/2 flow control.

### RH-108 — `UploadBlindBlob` (client-stream `BlindBlobChunkProto`) — `P0`
- **Auth:** `upload_token` on first chunk (single-use from `GetUploadForm`).
- **Phase 3 DECIDED:** (1) **Real `P0` bug:** `UploadBlindBlob` creates the `.percolator-part` staging file on disk (`Directory.CreateDirectory` + `FileStream CreateNew`, `UnauthenticatedDeliveryEndpoint.cs` ~L655–680) **before** validating `upload_token` inside the read loop — unauthenticated callers can churn disk I/O/directory entries with zero credential. Move file creation after token validation. (2) Enforce a **total-duration upload deadline** (max stream lifetime from first chunk) and max in-flight uploads per blinded-IP bucket (Tier-2, RH-003). ~~Runtime `.percolator-part` orphan sweep~~ — **overstated:** staging files use `FileOptions.DeleteOnClose` + `finally { File.Delete }`, so normal aborts don't leak; only hard `SIGKILL`/OOM orphans files and the boot-time initializer sweep already covers that.
- **Deep dive:** Slow-upload DoS — stream forever at minimum rate holding a staging file + stream slot (no total-duration deadline seen; only `PipeIdleTimeout` exists on pipes — verify an equivalent upload deadline). Chunk-index validation (monotonic from 0 — enforced?), `is_final_chunk` honor, declared `blob_id` consistency across chunks (checked), SHA-256 mismatch → abort (verified at line ~742). Token consume ordering vs blob size (consume at first chunk — can a multi-GB stream follow a token issued for `max_bytes` smaller? verify `TryConsumeUploadFormToken` binds byte ceiling).
- **Security review:** dedup/preimage semantics — attacker re-uploads known blob-id; overwrite policy of existing blobs.
- **Performance review:** max in-flight uploads, disk write throughput under parallel floods, hash compute cost, per-stream buffer memory.

---
- **Phase 3 (W3) — implemented:** `upload_token` validated and consumed on the first chunk **before** `Directory.CreateDirectory`/`FileStream` creation — unauthenticated callers can no longer churn disk. `UploadDeadline` (total-duration from first chunk) enforced; `DeleteOnClose`+`finally` retain the no-orphan guarantee.

## C. `AuthenticatedRelayService` — drain-token tenancy

Impl: `source/Percolator.Infrastructure/Transport/Endpoints/AuthenticatedRelayEndpoint.cs`

### RH-201 — `ConnectMailboxStream` (bidi stream: `MailboxStreamClientMessage` ↔ `MailboxStreamServerMessage`) — `P0`
- **Auth:** per-device `drain_token` in `AuthResponseProto` within 30s `MailboxStreamAuthTimeout` (added in phase 2). *(Note: this is Percolator's core encrypted-messaging push/drain pipe — equivalent to Signal's `/v1/websocket/` and gRPC `Messages.GetMessages` — not P2P FileTransfer.)*
- **Phase 3 DECIDED (Signal-Server parity):**
  1. **1 active stream per `(owner_identity_id, device_id)` with newer-displaces-older:** Register an active lease in `InMemoryMailboxNotificationBroker`; when a new stream authenticates for the same `(owner, device)`, immediately cancel/close the displaced older stream (matching Signal `FoundationDbMessagePublisher` `ConflictingMessageConsumerException` / WebSocket `4409` / gRPC `GetMessagesStreamClosed{conflicting_stream}`). Together with `MaxDevicesPerAccount` (RH-213, Signal `MAX_DEVICES = 6`), this bounds concurrent streams per account automatically.
  2. **Immediate stream revocation:** Terminate open streams for affected device(s) immediately upon `UnlinkDevice`, `DeleteAccount`, or `drain_token` rotation in `RegisterMailbox` (matching Signal `DisconnectionRequestManager`).
  3. **Slow-consumer backpressure & idle deadlines:** Cap in-flight unacknowledged envelopes at `256` (pause pushing further envelopes until `MailboxAckProto` arrives, matching Signal `DEFAULT_MAX_UNACKED_MESSAGES = 256`, plus delivery-loop clamp when a client reconnects ≥10 times without acking), and enforce write/idle timeouts (Signal: 60s gRPC idle).
  4. **Memory & privacy bugs to fix:** Drop `sentQueueIds` `HashSet<string>` once the initial persisted-queue replay finishes (currently grows without bound for the entire life of the stream), remove empty subscriber lists from `InMemoryMailboxNotificationBroker._subscribers` on dispose, and remove all `{OwnerId}`/`{DeviceId}` log calls (see RH-010).
- **Security review:** verify `AcknowledgeEnvelopeAsync(account, queueId)` scopes deletion strictly to `account` (cannot ack another tenant's or device's `queue_id`).
- **Performance review:** per-stream memory bounded; reconnect-storm cost throttled by auth rate limit.
- **Phase 3 (W1) — implemented:** `RelayHostingPolicy` fields added: `MaxDevicesPerAccount = 6`, `MaxUnackedEnvelopesPerStream = 256`, `MailboxStreamIdleTimeout = 60s` (values only — broker displacement/ack-window/idle enforcement still W2/W3).
- **Phase 3 (W2) — implemented:** `InMemoryMailboxNotificationBroker` rewritten single-consumer per `(owner, device)` — `Subscribe` atomically displaces the older subscriber (`TryComplete` ends its channel → its stream loop finishes after drained items flush); `DisplacedSubscriberCount` metric added; empty subscriber slots no longer accumulate (single-value map + `TryRemove(KVP)` cleanup on dispose/displacement). `Disconnect(account)` added as the revocation hook for `UnlinkDevice`/`DeleteAccount`/token-rotation wiring in W3.
- **Concerns:** displacement ends the older stream *silently* — the client sees a clean channel completion, not a gRPC status; Signal's `conflicting_stream` close reason is richer and may be wanted for client UX later. `sentQueueIds` bound + unacked-window + idle-timeout enforcement remain endpoint-side W3 work.
- **Phase 3 (W3) — implemented:** `ConnectMailboxStream` — pre-auth throttle + `RecordAuthFailure` on first-frame drain-token auth; `MailboxStreamIdleTimeout` (60s) applied to response waits; `sentQueueIds` dedup bounded (drops oldest beyond the unacked window). `IMailboxNotificationBroker.Disconnect(RelayDeviceAccountId)` added and invoked on unlink/rotate/delete; single-consumer displacement already landed W2.

### RH-202 — `GetRelayIdentity` (`GetRelayIdentityRequest`) — `P0`
- **Auth:** none — unauthenticated TOFU probe returning relay pubkey + PoP signature over caller's `challenge_nonce`.
- **Deep dive:** **Relay signing oracle**: server signs `"Percolator.RelayIdentityPop.v1" || pubkey || nonce` for any nonce — domain separation should prevent cross-protocol reuse, but verify the exact preimage bytes and that no other signing path shares the key/prefix. Replay value is nil (nonce chosen by prover), but the endpoint is free Ed25519 sign-on-demand — CPU cost asymmetry small; still rate-limit. Nonce must be 32B (enforced). Does response let attackers enumerate relay identity pre-auth — intended (TOFU).
- **Security review:** domain-separated preimage correctness; key-use separation from `GetDeliveryCertificate`/`server_signature` group signing — same key? Document.
- **Performance review:** trivial CPU; needs only per-IP throttle.

### RH-203 — `RegisterMailbox` (`RegisterMailboxRequest`) — `P0`
- **Auth:** account-IK PoP (`pop_signature` 64B over first-time claim); none for rotation via `existing_drain_token`.
- **Phase 3 RESOLVED (ACI model):** account `owner_identity_id` is a **random 128-bit ID** (`PublicIdentityId.New()`, e.g. `CreatePersonaDialogViewModel` ~L169), **not** derived from `identity_key` (unlike relay IDs via `DeriveRelayIdentityId` = `SHA-256("Percolator.RelayIdentity.v1" ‖ relaySigningPublicKey)[..16]`). Since the ACI cannot be cryptographically bound to the IK, enforce instead: (1) re-claim on an *existing* ACI requires the prior `identity_key` to match (IK pinning) or a valid `existing_drain_token` — fresh PoP with a *different* IK on an occupied ACI → `PermissionDenied` (blocks ACI hijack). **Schema gap (required):** `relay_mailbox_capabilities` does **not** store `identity_key` today (only `relay_prekey_bundles` does) — `RegisterMailbox` must persist `identity_key` on the capability/account record at first claim or a freshly-registered account that hasn't published prekeys has no stored IK to pin against; (2) squatting of *unregistered* ACIs is bounded by `ApprovalRequired` (default) + pending cap/TTL + the Tier-2 blinded-IP limiter (RH-003); (3) record "ACI = random UUID, not key-derived" in `DecisionRegister.md` (QMS checklist item 7).
- **Deep dive:** Sybil registration → pending-queue flood (cap 1000, TTL 7d — but that's ~143/day of free spam slots); `ApprovalRequired` default means human moderation per registration — operator DoS via queue spam. Client-chosen `drain_token`/`delivery_token` entropy — degenerate gate per RH-004. Rotation path: `existing_drain_token` bearer → whoever holds old token rotates to new — theft persistence (accept; document). `identity_key` pinning on re-register (per resolved rule 1); `registration_id` range checks.
- **Security review:** PoP preimage/domain separation; blocked-ACI re-registration; identity-key substitution on re-register.
- **Performance review:** Ed25519 verify + DB insert per attempt; pending-cap bookkeeping race under concurrency.
- **Phase 3 (W2) — implemented:** `identity_key` column added to `relay_mailbox_capabilities` in both providers (new EF migration `AddMailboxCapabilityIdentityKey` for Postgres; Sqlite `EnsureMissingColumnsAsync` auto-adds `identity_key BLOB NOT NULL DEFAULT` on vault open). `IRelayMailboxCapabilityStore.RegisterDeviceAsync` gained `IdentityKey?` — pinned at first claim; a PoP re-claim of an occupied ACI under a *non-matching* IK now fails `MAILBOX_OWNERSHIP_MISMATCH` unless a matching drain token is presented. `AuthenticatedRelayEndpoint.RegisterMailbox` passes the verified request IK through. `LinkDeviceAsync` propagates the pinned IK to linked device rows.
- **Concerns:** IK pin is stored per *device row* (all rows share the account IK — same value, duplicated storage); a cleaner normalized design would put it on `relay_aci_identity_key_pins` (which already exists for credential issuance) — kept on the capability row because RegisterMailbox's claim path owns device rows, and the ACI-pin table is consulted by a different RPC family; reconciling the two pin tables is a follow-up if they ever diverge. Pin is immutable by design — account IK rotation requires `DeleteAccount` + re-claim (matches Signal's ACI↔IK permanence).

### RH-204 — `PublishPreKeyBundle` (`PublishPreKeyBundleRequest`) — `P0`
- **Auth:** `drain_token` (bearer).
- **Deep dive:** Expensive verification per publish: `prekey_signature` Ed25519 verify + per-PQOPK signature verify (each `PqPreKeyProto` carries a 64B signature over a 1569-byte key, up to `MaxOneTimePreKeysPerIdentity`=100) → CPU-bound batch verify. **Phase 2:** now consumes the per-(account, op) rate budget (120/min) — residual crypto-CPU cost within that budget still needs quantifying. Storage amplification: repeated publishes rewrite up to ~157KB key material per call. `identity_key` pinned-on-first-publish — race on first publish (two publishes, different IK). `signed_prekey_id`/`key_id` collision semantics; `registration_id` consistency vs RegisterMailbox; PQSPK vs PQOPK handling; empty `one_time_prekeys` allowed — publish-with-empty to neuter own pool?
- **Security review:** signature domain separation for pq signatures; key_id reuse; stale-bundle overwrite semantics.
- **Performance review:** batch-verify cost bound; write size cap; consider publish-frequency cap per account.
- **Phase 3 (W3) — audited:** no server-side batch verify exists — signatures stored unverified, verified client-side on consume (Signal parity). The 100-PQOPK count ceiling is enforced in `RelayHostedPreKeyBundle.Create`. **Concern:** a malicious publisher can upload garbage signatures that fail only on client verify — the (caller-to-target) fetch limiter (RH-206) bounds re-fetch cost; no server verify planned (CPU asymmetry favors the attacker).

### RH-205 — `GetPreKeyStatus` (`GetPreKeyStatusRequest`) — `P2`
- **Auth:** `drain_token`.
- **Deep dive:** Low-risk read of own counts (`one_time_prekey_count`, `pq_one_time_prekey_count`). Token-only auth — no abuse beyond info already owned. Verify it can't be used to distinguish drain-token validity vs missing bundle (oracle for token guessing: `found=false` vs `PermissionDenied` ordering).
- **Security review:** response minimality; no cross-account data.
- **Performance review:** point read; no concerns.

### RH-206 — `FetchPreKeyBundle` (`FetchPreKeyBundleRequestProto`) — `P0`
- **Auth:** `drain_token`; rate-limited.
- **Deep dive (Signal-Server comparison):** Percolator currently applies a flat `120/min` caller-only limit (`InMemoryAuthenticatedMemberRateLimiter`), allowing a single tenant to drain a victim's entire 100-key PQOPK pool in **50 seconds** (`HAZ-PREKEY-POOL-STARVATION`). By contrast, `Signal-Server` enforces `RateLimiters.For.PRE_KEYS` with a **bucket size of `6` and refill of `1 permit per 10 minutes`**, keyed on **`(sourceAci.sourceDevice -> targetUuid.targetDevice)`** (`RateLimitKeys.preKeyLimiterKey`), plus a caller-wide cap. Add a tight `(caller -> target)` prekey-fetch bucket alongside caller-wide throttling. Verify atomicity of PQOPK claim (row-lock/CAS semantics so concurrent fetches never dispense the same one-time key twice) and last-resort PQSPK fallback semantics.
- **Security review:** `NotFound` after valid caller auth + `(caller -> target)` rate limit matches Signal `KeysGrpcService`; association metadata (caller→target) on authenticated fetch is `HAZ-FIRST-CONTACT-ASSOCIATION` (prefer `FetchPreKeyBundleAnonymous` with UAK where possible).
- **Performance review:** bounded memory + TTL eviction in limiter; claim transaction cost.
- **Phase 3 (W3) — implemented:** (caller-to-target) PRE_KEYS pair bucket via `_preKeyFetchPairLimiter` (`PreKeyFetchBurst`=6 / `PreKeyFetchRefillInterval`=10min) — one caller cannot pool-starve a victim; member op-bucket on `FetchPreKeyBundle` retained.

### RH-207 — `SendInitialHandshake` (`SendInitialHandshakeRequestProto`) — `P1`
- **Auth:** `drain_token`; rate-limited.
- **Deep dive:** Any tenant can enqueue sealed-sender envelopes to arbitrary `recipient_identity_id` — harassment/abuse vector within rate budget; ~~`expires_at_utc` caller-chosen~~ — **verified:** server stamps `EnvelopeTtl` itself and ignores the client hint (phase 2). Recipient device/registration fields let sender dictate routing — mismatched-device response leaks device roster (same oracle as RH-101 — fold per RH-005 matrix). Caller→recipient association logged in relay metadata — privacy review (RH-010).
- **Security review:** expiry ceiling; envelope size vs quota; whether recipient can distinguish/reject.
- **Performance review:** mailbox write cost; quota accounting per recipient.

### RH-208 — `IssueAuthCredential` (`IssueAuthCredentialRequest`) — `P1`
- **Auth:** `drain_token`.
- **Deep dive:** zkgroup `AuthCredentialWithPniResponse` issuance — credential farming (unbounded issuance → batch harvest for later anonymous use); `redemption_time_epoch_seconds` must be UTC-midnight aligned (enforced) — verify range bound (can't request years-ahead credentials); ~~issuance rate limit absent~~ **phase 2:** now rate-limited per-(account, op). Unconfigured path returns `Unimplemented` — fine, but ensure config detection is startup-fail-closed vs per-call. Compromise of `server_secret_params` makes these forgeable (see RH-009).
- **Security review:** credential TTL granularity abuse; linkability guarantees rely on params correctness.
- **Performance review:** zk credential issuance cost per call — significant crypto; needs rate limit.

### RH-209 — `GetDeliveryCertificate` (`GetDeliveryCertificateRequest`) — `P1`
- **Auth:** `drain_token`.
- **Deep dive:** Issues libsignal `SenderCertificate` signed by relay key — sealed-sender trust root. Can a tenant farm certificates with attacker-chosen parameters (certificate contents — what's embedded: identity, device, expiry)? Cert TTL; serial/uniqueness; can certs be used to impersonate other tenants' devices (verify subject binding to caller's ACI/device). Relay signing-key use here vs RH-202 — domain separation of signatures.
- **Security review:** subject binding; expiry floor/ceiling; farmed-cert revocation (none — TTL is the bound).
- **Performance review:** sign+serialize per call — ~~add to rate-limit list~~ **phase 2:** now rate-limited per-(account, op).

### RH-210 — `GetUploadForm` (`GetUploadFormRequest`) — `P0`
- **Auth:** `drain_token`.
- **Deep dive:** Mints 32-byte single-use upload bearer tokens with a caller-declared `max_bytes` ceiling — **token farming**: hoard N tokens → aggregate upload capacity N×ceiling bypassing per-token bound. ~~verify `RelayEphemeralTokenStore` caps outstanding tokens per account~~ — **confirmed gap:** global 10k-slot store is exhaustible by one tenant farming tokens → issuance leaky bucket (`burst 16`/`1/min`) decided (no `OwnerIdentityId` on token entries — privacy, see above). ~~`max_bytes` upper bound enforced server-side?~~ — **confirmed gap:** any positive `int64` accepted → `1..100 MiB` bound decided. Token → blob/profile consume linkage (any token usable for both surfaces? — acceptable once bounded). ~~No rate limit on minting~~ **phase 2:** minting now rate-limited per-(account, op); farming ceiling = store caps × rate budget.
- **Phase 3 DECIDED:** (1) **Token entropy verified** — `RandomNumberGenerator.GetBytes(32)` = 256-bit OS CSPRNG, no change needed. (2) Key `_uploadTokens` (and `_transferCredentials`/`_provisioningCodes` per RH-004) by **`SHA-256(token)`** (`Bytes32Key`) — eliminates raw bearer tokens held in RAM and `StringComparer.Ordinal` timing variance. (3) Bound farming on the **authenticated issuance RPC** via a per-account leaky bucket on `GetUploadForm` (`burst 16`, `refill 1/min`) — **not** an outstanding-token cap: storing `OwnerIdentityId` on `_uploadTokens` entries would link anonymous upload tokens (`blob_id`/`blinded_locator`) to the account in relay RAM (`IU-METADATA-MINIMIZATION` violation; Signal bounds the same class at issuance via `RateLimiters.For.*`, never links consume-path tokens). Entries in `_uploadTokens`/`_transferCredentials`/`_provisioningCodes` stay unlinked. (4) Enforce **`max_bytes` bound (`1..100 MiB`)** at `GetUploadForm` issuance (rejects `<=0`/`>100 MiB`); optional `purpose` byte to split profile-vs-blob tokens is unnecessary once `max_bytes` + issuance bucket land.
- **Security review:** ~~token entropy~~ verified (256-bit CSPRNG); outstanding-token cap + expiry + single-use atomicity + cross-surface scope per decisions above.
- **Performance review:** token store memory growth; issuance cost trivial → flood minting.
- **Phase 3 (W1) — implemented:** `RelayHostingPolicy` fields added: `MaxUploadBlobBytes = 100 MiB`, `UploadDeadline = 10 min`, `DownloadIdleTimeout = 60s`, and issuance-budget fields (`UploadFormIssuanceBurst = 16` + `UploadFormIssuanceRefillInterval = 1min`; `TransferCredentialIssuanceBurst = 2` + `TransferCredentialIssuanceRefillInterval = 5min`; `PreKeyFetchBurst = 6` + `PreKeyFetchRefillInterval = 10min`) expressing the decided burst+refill shape. Values only — bucket implementation lands in W2.
- **Phase 3 (W2) — implemented:** `RelayEphemeralTokenStore` rewritten SHA-256-keyed — `_uploadTokens`, `_transferCredentials`, `_provisioningCodes` all keyed by `Bytes32Key(SHA-256(token))`; raw bearer bytes no longer held in RAM as map keys. `IssueUploadFormToken` enforces `maxBytes ∈ [1, MaxUploadBlobBytes]` at issuance. Entries carry no `OwnerIdentityId` (per DECIDED privacy constraint).
- **Concerns:** no outstanding-token-per-account policy field was added — the DECIDED privacy constraint forbids `OwnerIdentityId` on token entries, so there is nothing to enforce a store-side cap against; farming is bounded solely by issuance-bucket rate × token TTL. Issuance leaky buckets themselves are still policy values only — the `GetUploadForm`/`GetTransferRelayCredential` bucket wiring lands in W3 alongside `IPreAuthRateLimiter`.
- **Phase 3 (W3) — implemented:** `GetUploadForm` issuance bucket via `_uploadFormIssuanceLimiter` (`UploadFormIssuanceBurst`=16 / `UploadFormIssuanceRefillInterval`=1min) per `OwnerIdentityId` — the privacy-preserving anti-farm bound; `_uploadTokens` entries remain free of `OwnerIdentityId` and are `SHA-256`-keyed (W2). `max_bytes` upper bound (1..100 MiB) enforced at issuance.

### RH-211 — `GetTransferRelayCredential` (`GetTransferRelayCredentialRequest`) — `P1`
- **Auth:** `drain_token`; rate-limited.
- **Phase 3 DECIDED (issuance bucket — required for RH-501's `MaxConcurrentPipesPerCredential = 4`):** at 120/min minting × 15-min TTL, one tenant holds up to ~1,800 active reusable credentials — `4` pipes × N credentials still saturates all 16 global pipe slots and farms the 10k `_transferCredentials` map. Fix: **tight per-account issuance leaky bucket on `GetTransferRelayCredential` (burst `2`, refill `1/5 min`)** so `MaxConcurrentPipesPerCredential` binds a real ceiling. **Privacy constraint:** `_transferCredentials` entries must stay free of `OwnerIdentityId` (linking anonymous transfer tokens → account in RAM would violate `IU-METADATA-MINIMIZATION`; Signal bounds farming at the authenticated issuance RPC the same way — `CloudflareTurnCredentialsManager`).
- **Deep dive:** Issues **reusable TTL** bearer token (not single-use) accepted by SwarmTracker Announce + OpenPipe. TTL length vs reuse window — stolen credential = bandwidth theft until expiry; verify expiry returned is enforced at consume time (`ValidateTransferCredential`). Credential scope: same token on Announce+Pipe+any future consumers — least-privilege split needed? Volume of issuance at 120/min × TTL = effective concurrent credentials.
- **Security review:** binding to account/device for audit; revocation on abuse; TTL ceiling.
- **Performance review:** validation cost per pipe/announce call; store size growth.
- **Phase 3 (W3) — implemented:** `GetTransferRelayCredential` issuance bucket (`TransferCredentialIssuanceBurst`=2 / refill 1/5min) — bounds live 15-min-TTL credentials so the per-credential pipe cap (RH-501) cannot be bypassed by minting more credentials.

### RH-212 — `GetDeviceProvisioningCode` (`GetDeviceProvisioningCodeRequest`) — `P1`
- **Auth:** `drain_token`.
- **Phase 3 DECIDED (`DeviceId.Primary` gate — Signal `DeviceController.generateLinkDeviceToken` parity):** restrict provisioning-code issuance to `callerAccount.DeviceId == DeviceId.Primary` — a compromised secondary must not be able to mint codes that attach *new* devices (privilege escalation → persistence). Same device-privilege model as RH-214 (primary unlinks secondaries; secondary unlinks only itself; nobody unlinks primary).
- **Deep dive:** Mints short-lived single-use provisioning codes consumed by `LinkDevice`. Code entropy/length vs online brute force through `LinkDevice` — **phase 2** added a per-`OwnerIdentityId` attempt throttle, but **phase 3 audit** found it unsafe (unauthenticated caller-claimed key → OOM + victim lockout); RH-213 removes it — `LinkDevice` is instead protected by the Tier-2 blinded-IP limiter (RH-003), and 256-bit codes make guessing infeasible anyway. Code farming → many valid codes outstanding (increase brute-force surface — bound outstanding codes per account). `TryConsumeDeviceProvisioningCode(code, ownerIdentityId)` — verify code is scoped to issuing account (can another tenant consume my code?).
- **Security review:** code entropy ≥ ~80-bit or rate-limited guesses; single-use atomicity; expiry.
- **Performance review:** trivial mint; flood → store growth.
- **Phase 3 (W3) — implemented:** `GetDeviceProvisioningCode` restricted to `callerAccount.DeviceId == DeviceId.Primary` (`FailedPrecondition` otherwise) — Signal `generateLinkDeviceToken` parity; a compromised secondary cannot mint link codes.

### RH-213 — `LinkDevice` (`LinkDeviceRequest`) — `P0`
- **Auth:** `provisioning_code` (single-use, 256-bit hex from `GetDeviceProvisioningCode`) — no drain token on the request.
- **Phase 3 audit regressions & Signal parity:**
  1. **MUST FIX (`3893b6c1` OOM + lockout regression):** `LinkDevice` currently calls `_rateLimiter.TryConsumeAsync(ownerIdentityId, "LinkDevice")` on the **unauthenticated, caller-claimed `OwnerIdentityId`** before verifying `provisioning_code`. Because `InMemoryAuthenticatedMemberRateLimiter` never evicts or bounds keys, random 16-byte `OwnerIdentityId` floods grow the dictionary until `DOTNET_GCHeapHardLimit` (384 MiB) OOM-crashes the relay, and 120 bogus requests/min against a known victim ACI permanently lock out legitimate device linking. Since `provisioning_code` is 32 CSPRNG bytes (256 bits), online guessing is already cryptographically infeasible — remove unauthenticated `OwnerIdentityId` keying here and protect `LinkDevice` via the pre-auth limiter (RH-003).
  2. **Enforce `MaxDevicesPerAccount` cap (Signal parity):** `Signal-Server` enforces `AccountsManager.MAX_DEVICES = 6` (`DeviceLimitExceededException`); Percolator currently enforces no linked-device ceiling, enabling unbounded per-account device rows, fan-out amplification, and concurrent mailbox streams (RH-201).
  3. **Enforce degenerate-secret gate on `new_drain_token`:** Apply RH-004 validation on `request.NewDrainToken`.
- **Deep dive:** Verify `new_device_id` collision rejection, `new_registration_id` range (1..16383), single-use atomicity (`_provisioningCodes.Remove` under lock — verified atomic), and visibility in `ListDevices`.
- **Security review:** code scoped to `owner_identity_id` (verified); post-link unlinkability via `UnlinkDevice` + stream revocation.
- **Performance review:** in-memory token consume before any Postgres write.
- **Phase 3 (W1) — implemented:** `RelayHostingPolicy.MaxDevicesPerAccount = 6` field added (enforcement lands W3); `ClientBearerSecret` degenerate-secret gate VO created (wired into `LinkDevice` in W3).
- **Phase 3 (W3) — implemented:** `LinkDevice` — `ClientBearerSecret` degenerate gate on the new drain token + `MaxDevicesPerAccount`=6 enforcement (count check before link).

### RH-214 — `UnlinkDevice` (`UnlinkDeviceRequest`) — `P1`
- **Auth:** `drain_token` of authenticated device; `target_device_id` selects victim device.
- **Phase 3 DECIDED (primary-device authority — confirmed gap):** `UnlinkDevice` (`AuthenticatedRelayEndpoint.cs` ~L935–957) currently lets **any** authenticated secondary device unlink `DeviceId.Primary` → compromised secondary causes owner lockout. Fix (Signal `DeviceController` parity): **always reject `target_device_id == DeviceId.Primary`** in `UnlinkDevice` (removing the primary is account-level destruction and belongs to `DeleteAccount`); a secondary device may unlink **only itself**; only `DeviceId.Primary` may unlink *other* secondary devices. Unlink of a secondary revokes that device's drain token **and** disconnects its active `ConnectMailboxStream` immediately (RH-201 revocation hook).
- **Deep dive:** Residual — mass-unlink by a single compromised secondary (rate limit + revoke caller tokens on anomaly?); does unlink also purge the device's pending envelopes.
- **Security review:** device-privilege model (primary vs secondary authority); audit; revocation propagation to mailbox stream + tokens.
- **Performance review:** trivial; revocation fanout cost.
- **Phase 3 (W3) — implemented:** unconditional `target_device_id == DeviceId.Primary` reject; secondary may unlink only itself; primary may unlink secondaries. Unlink revokes the device token row and calls `broker.Disconnect` (immediate stream cut).

### RH-215 — `ListDevices` (`ListDevicesRequest`) — `P2`
- **Auth:** `drain_token`.
- **Deep dive:** Read-only device roster — main risk is drain-token-only auth (a stolen token enumerates the account; detection aid for owners though). Verify no extra metadata leaks (registration ids only — fine).
- **Security review:** minimality ok; consider using response as anomaly-detection signal.
- **Performance review:** trivial.

### RH-216 — `DeleteAccount` (`DeleteAccountRequest`) — `P0`
- **Auth:** `drain_token` (primary device) **+** account-IK `pop_signature` + timestamp ±5min skew.
- **Phase 3 DECIDED (primary-device enforcement — confirmed gap):** the ticket assumes "primary device" auth but `DeleteAccount` **never checks `callerAccount.DeviceId == DeviceId.Primary`** — a compromised secondary could delete the account. Fix: enforce `callerAccount.DeviceId == DeviceId.Primary` alongside the drain token + PoP + timestamp window.
- **Deep dive:** Destructive — verify deletion completeness: mailboxes, prekey bundles, profiles, blobs, group state, **pending/moderation registration rows (currently not purged)**, swarm/pipe artifacts all purged; **disconnect active `ConnectMailboxStream` sessions immediately** (RH-201 revocation hook). Replay within ±5min window after legitimate delete — harmless (already deleted) but check signature-malleability across other payloads (domain-separated preimage?). Does `timestamp_unix_seconds` get bound inside the signed payload (else signature is timeless → permanent delete-capability). Post-delete ACI re-registration — is a deleted account's ACI immediately re-claimable by anyone (hijack of recycled identity)? Blocked/latched decisions interaction.
- **Security review:** proof preimage includes timestamp + action tag; primary-device-only enforcement; tombstone/ACI-reservation policy decision.
- **Performance review:** cascaded delete cost — big accounts → long transaction; async vs sync deletion.

---
- **Phase 3 (W3) — implemented:** `DeleteAccount` requires `callerAccount.DeviceId == DeviceId.Primary`; purge includes moderation rows via new `IPendingMailboxRegistrationRepository.DeleteByApplicantAsync` (Sqlite+Postgres+decorator+stubs); all device streams disconnected via `broker.Disconnect` per device.

## D. `AnonymousGroupRelayService` — zk-presentation group state

Impl: `source/Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs`
~~**Missing feature gate:** add `IsFeatureEnabled(RelayFeatureFlags.Groups)` to all three RPCs~~ — **phase 2 FIXED** (RH-012): all three RPCs reject with `PermissionDenied` when `Groups` is disabled.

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
- **Phase 3 (W3) — audited:** `CommitRosterMutation` already holds the decided properties — ZK presentation verified inside `ledger.CommitMutation` (role authz `UnauthorizedMutation` maps to `PermissionDenied`), per-channel mutation lock serializes writers, base-epoch check + persistence CAS maps to `Aborted` on conflict. Pre-auth ingress limiter (RH-003) covers proof-verify flooding since anonymous group callers carry no member id. No code change required.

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
- **Auth:** `relay_transfer_credential` (reusable TTL bearer from RH-211) + BitTorrent-style per-session `peer_key` (see RH-402).
- **Deep dive:** Registry-flooding — with one valid credential: 256 swarms × 64 peers = 16k entries churning every 5-min TTL; re-announce refresh semantics (re-announce extends TTL *only* when presenting matching `peer_key`). **Peer-ID hijack bug (`InMemorySwarmTrackerRegistry.cs:L113`):** Currently `peers[peerKey] = new SwarmPeerEntry(...)` blindly overwrites any existing peer with the same `ephemeral_peer_id`, allowing a co-member who sees `ActiveEphemeralPeerIds` to overwrite another peer's role/entry — binding slots to `SHA-256(peer_key)` on first `Announce` (BitTorrent BEP 7 / BEP 15 `key` semantics) closes this alongside RH-402. `peer_role` restricted to 1/2. **Audit bug found:** `ExchangeSwarmTrackerEndpoint.cs:L96–100` sets `response.StunHost = stunEndpoint.Address.ToString()`, which returns `"0.0.0.0"` to remote clients when the STUN responder binds `0.0.0.0` (`ServeEnvBinder`). Also fix `GrpcSwarmTrackerClient.ResolveTransferCredentialAsync` on `Announce` so it matches the target `RelayEndpoint` rather than picking `.FirstOrDefault()` across all persona bindings.
- **Security review:** credential→swarm tenancy check + `peer_key` ownership binding; peer-id uniqueness; roster disclosure scope.
- **Performance review:** announce cost; registry memory bound; TTL sweep efficiency.
- **Phase 3 (W2) — implemented:** `SwarmAnnounceRequestProto` gained `peer_key` (field 5, required 32B); `InMemorySwarmTrackerRegistry.Announce` stores `Bytes32Key(SHA-256(peer_key))` on `SwarmPeerEntry`, refreshes TTL only on digest match, rejects mismatch with `SWARM_PEER_KEY_MISMATCH` → `PermissionDenied`; `StunHost` `"0.0.0.0"` bug fixed (host omitted on unspecified binds, port still reported); `GrpcSwarmTrackerClient.ResolveTransferCredentialAsync` now matches the registration whose `Endpoint` equals the target relay (cross-persona `FirstOrDefault` leak closed). Coverage: `PeerKey_OwnershipBinding_BlocksHijackAndGriefing`, `Announce_WithConflictingPeerKey_IsDenied`.
- **Concerns:** a 5-min-TTL-expired slot is reclaimable by *any* peer_key — takeover of a stale `ephemeral_peer_id` is possible between TTL expiry and the owner's next refresh. Accepted (BitTorrent-consistent: the id is ephemeral, the roster carries no durable state), but peers relying on stable peer-ids across long pauses could observe a silent slot handoff.
- **Phase 3 (W4) — verified:** `peer_key` binding landed — `InMemorySwarmTrackerRegistry` stores `SHA-256(peer_key)` per `(swarm, ephemeral_peer_id)` slot, re-announce with mismatched key → `SWARM_PEER_KEY_MISMATCH` (closes the L113 blind-overwrite hijack); swarm/peer caps + 5-min TTL enforced; `StunHost` omitted when the responder binds an unspecified address (`0.0.0.0` leak fixed W2).

### RH-402 — `Unregister` (`SwarmUnregisterRequestProto`) — `P0`
- **Auth:** **phase 2** added `relay_transfer_credential`, **but phase 3 audit uncovered severe privacy regressions + unresolved peer-ownership griefing.**
- **Phase 3 audit regressions in `3893b6c1` (`GrpcSwarmTrackerClient.cs:L115–160`):**
  1. **Cross-persona / cross-relay identity leak (`SYS-ISOLATED-PERSONAS`, `HAZ-CROSS-RELAY-IDENTITY-CORRELATION`):** `ResolveTransferCredentialAsync` resolves a missing credential via `registrations.SelectMany(r => r.Bindings).FirstOrDefault()`, ignoring which persona owns the transfer and which relay `exchangeUri` targets — sending Persona A's `OwnerIdentityId` to Relay B.
  2. **Temporal de-anonymization & missing caller plumbing (`IU-METADATA-MINIMIZATION`):** Zero production callers (`TransferSessionRuntime`, `SwarmCoordinator`, `FileTransferActionHandler`) pass `transferCredential` to `UnregisterAsync` (and 5/6 omit `relayEndpoint`). Every transfer cancel/pause/vault-lock therefore triggers an authenticated `GetTransferRelayCredential(OwnerIdentityId)` RPC milliseconds before `SwarmTracker.Unregister(SwarmRendezvousId, EphemeralPeerId)`, letting the relay operator link `OwnerIdentityId` to the anonymous swarm while slowing vault-lock teardown (`SYS-LOCK-TEARDOWN-AND-ZEROIZATION`).
  3. **In-swarm griefing residual:** `relay_transfer_credential` proves tenancy, not ownership of `(SwarmRendezvousId, EphemeralPeerId)` — any swarm peer (which learns all `ActiveEphemeralPeerIds` from `Announce`) can unregister every other peer.
- **Phase 3 DECIDED — Secure BitTorrent Tracker `peer_key` (BEP 7 / BEP 15 `key` parameter, upgraded to 32B CSPRNG/PRF):**
  - Standard hardened BitTorrent trackers separate **tenancy** (passkey / `relay_transfer_credential` on `Announce`) from **peer-slot ownership** (a client-generated secret **`key`** sent on `Announce` and `event=stopped`/`Unregister`, never disclosed in the peer list):
    1. Client supplies a 32-byte secret `peer_key` (e.g., deterministically derived in RAM inside `GrpcSwarmTrackerClient` as `HMAC-SHA256(ephemeralInstanceSeed, swarmRendezvousId || ephemeralPeerId)` and zeroized on dispose/lock — zero domain signature churn across callers, cryptographically random and unlinkable per `(swarm, peer_id)` to the relay).
    2. On `Announce`: relay validates `relay_transfer_credential` (tenancy) and stores `SHA-256(peer_key)` in `SwarmPeerEntry`; if an unexpired slot for `ephemeral_peer_id` already exists with a different `peer_key`, reject with `PermissionDenied` (closes RH-401 hijack too).
    3. On `Unregister`: request carries `(swarm_rendezvous_id, ephemeral_peer_id, peer_key)` — **no `relay_transfer_credential` required**. Relay checks `FixedTimeEquals(SHA-256(peer_key), entry.PeerKeyDigest)` in O(1) RAM and removes the entry. Proves both prior authenticated tenancy and exact peer ownership, prevents in-swarm griefing, and completely eliminates `GetTransferRelayCredential` calls on teardown.
- **Done when:** `peer_key` ownership binding implemented on `Announce` + `Unregister`; cross-persona leak & temporal correlation eliminated.
- **Phase 3 (W2) — implemented:** `SwarmUnregisterRequestProto` field 3 is now `peer_key` (breaking proto change — `relay_transfer_credential` removed entirely); endpoint drops the credential check and requires 32B `peer_key`; `InMemorySwarmTrackerRegistry.Unregister` removes the slot only on `SHA-256(peer_key)` digest match (returns `false` on mismatch — indistinguishable from absent peer). `GrpcSwarmTrackerClient` derives `peer_key = HMAC-SHA256(ephemeralInstanceSeed, rendezvousId ‖ ephemeralPeerId)` with a per-process 32B CSPRNG seed zeroized on `Dispose`; `UnregisterAsync` no longer resolves or sends a transfer credential — the pre-teardown `GetTransferRelayCredential` RPC (temporal de-anonymization) is eliminated and `IDistributedTrackerPort.UnregisterAsync` drops the `transferCredential` param. Coverage: `Unregister_WithForeignPeerKey_LeavesPeerTracked`.
- **Concerns:** `peer_key` derives from a *process-lifetime* seed — after a client restart the seed is gone, so a crashed-and-restarted client cannot unregister its old slot (it TTLs out in ≤5 min; a re-announce with the same `ephemeral_peer_id` would be rejected until expiry). Acceptable because `ephemeral_peer_id` is itself per-session, but a mid-transfer client restart loses the ability to reclaim the slot early. `IDistributedTrackerPort.UnregisterAsync` signature change is source-breaking for any out-of-tree implementers (none in-repo besides `RecordingTrackerPort`).

---
- **Phase 3 (W4) — verified:** `Unregister` authenticates purely on `peer_key` digest match — no credential RPC on teardown; client derives `peer_key = HMAC-SHA256(peerKeySeed, rendezvousId || ephemeralPeerId)` deterministically and zeroizes it after use.

## F. `TransferPipeService` — raw relayed byte pipe

Impl: `source/Percolator.Infrastructure/Transport/Endpoints/ExchangeTransferPipeEndpoint.cs`,
`InMemoryTransferPipeBroker` (opt-in `TransferPipe` flag; caps: 16 concurrent pipes, 10 MiB/s/pipe, 2 GiB/session, 60s idle)

### RH-501 — `OpenPipe` (bidi stream `PipeChunkProto`) — `P0`
- **Auth:** `relay_transfer_credential` + 32B `rendezvous_token` on first frame only.
- **Phase 3 DECIDED (bandwidth policy):** Current opt-in model (`TransferPipe` **disabled** in `DefaultCore`; when explicitly enabled by operator: `16` concurrent pipes × `10 MiB/s` = ~160 MiB/s ceiling, `2 GiB/session`, `60s` idle timeout) is **accepted** under `SYS-FILETRANSFER-DIRECT-DATAPLANE-AND-DISCLOSURE` (mandatory pre-transfer P2P privacy disclosure + strictly volatile RAM-only relay fallback). **Per-credential fairness (decided):** add `MaxConcurrentPipesPerCredential = 4` on `RelayHostingPolicy` so one tenant can't monopolize all 16 slots.
- **Deep dive (remaining implementation verification):** `MaxFramePayloadBytes` is already enforced on both initial and subsequent frames (`EnqueueValidatedPayloadAsync`) and `TryReserveSessionBytes` enforces `MaxBytesPerSession` mid-stream (`ExchangeTransferPipeEndpoint.cs`). Verify: (1) initiator slot release in `InMemoryTransferPipeBroker` when peer never joins or client aborts mid-wait; (2) third-party join race on an already-paired `rendezvous_token` cannot disrupt an active pipe or leak a slot; (3) ~~whether one credential monopolizing all 16 pipe slots needs a per-credential cap~~ — **decided: `MaxConcurrentPipesPerCredential = 4`.**
- **Phase 3 (W1) — implemented:** `RelayHostingPolicy.MaxConcurrentPipesPerCredential = 4` field added (broker-side enforcement lands W3).
- **Security review:** metadata exposure of paired parties (relay sees both connection IPs in volatile socket state — accepted per `SYS-FILETRANSFER-DIRECT-DATAPLANE-AND-DISCLOSURE`).
- **Performance review:** buffer memory per pipe; streaming loop cancellation on peer abort; GC pressure at 160 MiB/s vs `DOTNET_GCHeapHardLimit` (384 MiB — note `.ToByteArray()` allocations per frame in `PumpInboundAsync`).

---
- **Phase 3 (W3) — implemented:** `MaxConcurrentPipesPerCredential`=4 enforced in the pipe broker — pipes counted per `SHA-256(credential)` digest (no `OwnerIdentityId` on the OpenPipe path, preserving anonymity); exceeded yields `PIPE_CREDENTIAL_CONCURRENCY_EXCEEDED` mapped to `ResourceExhausted`. Binding force comes from the `GetTransferRelayCredential` issuance bucket (burst 2 / refill 1/5min) limiting live credentials per account (RH-211).

## G. UDP STUN responder

Impl: `source/Percolator.Infrastructure/Transport/UdpStunResponderService.cs`
(UDP 3478; gated by `SwarmTracker` flag; 1s fixed-window counter, `MaxTrackedRateLimitIps` 4096)

### RH-601 — STUN binding responder — `P0`
- **Deep dive (audit bugs confirmed):**
  1. **Spoofed-IP eviction reset bug (`UdpStunResponderService.cs:L439–442`):** When `_rateLimits.Count >= MaxTrackedRateLimitIps (4096)` and a new IP arrives, `TryConsumeRateLimit` calls `_rateLimits.Clear()`, wiping rate limits for *all* IPs. A 4,096-packet/s spoofed-UDP burst continually resets all per-IP limits.
  2. **Indefinite raw-IP RAM retention (`IU-METADATA-MINIMIZATION`):** `_rateLimits` stores raw `IPAddress` keys with **zero TTL pruning** and does not clear on `StopListenerLocked()` — on low-traffic relays (< 4,096 unique visitors), every visitor's raw IP remains resident in heap memory until process exit. Key on fixed-size slots / `HMAC-SHA256(rotatingBootSecret, ipBytes)` with current-second comparison + add a **global pps ceiling** (since UDP source IPs are spoofable).
  3. **Amplification & codec review:** `Rfc5389StunCodec.TryBuildBindingResponse` only emits 32B (IPv4) or 44B (IPv6) `XOR-MAPPED-ADDRESS` responses for valid ≥20B Binding Requests (≤2.2× amplification, zero error responses — good).
- **Security review:** RFC 5389 minimal surface verified (Binding Request → `XOR-MAPPED-ADDRESS` only); STUN port fingerprinting accepted only when opt-in `SwarmTracker` is enabled.
- **Performance review:** global pps cap + fixed-size allocation-free slot table (no `Dictionary.Clear()` thrash or `IPAddress` heap retention).
- **Done when:** global pps cap + spoof-resistant blinded slot table implemented; external scan + flood test bounded.
- **Phase 3 (W2) — implemented:** `_rateLimits` `Dictionary<IPAddress>` replaced by a fixed `RateSlot[]` table (size = `MaxTrackedRateLimitIps`) keyed by `HMAC-SHA256(bootSecret, ipBytes)` — no raw IPs in RAM, no `Clear()` reset bug (collisions evict one slot, not all), boot secret zeroized on dispose. `UdpStunResponderOptions.MaxGlobalRequestsPerSecond = 1000` adds the global pps ceiling evaluated before per-source limits.
- **Concerns:** `MaxGlobalRequestsPerSecond` is a process option, not a policy field — a relay handling many simultaneous swarm announces could need tuning above 1000 pps; the value is a default, not empirically derived. Fixed-window counters (per-second reset) still allow a 2× boundary spike, same as before.

---

## Tracking, QMS Alignment & Verification

- [ ] **QMS updates (Signal parity & canonical port alignment — update QMS wherever it diverges from Signal):**
  1. `DEC-CANONICAL-PORT-RANGE` (`source/DecisionRegister.md`): expand `5100–5199` from self-hosted Exchanges only to all Percolator relay listeners (`ServeBindEndpoint`) and client `RelayEndpoint` connections (RH-001).
  2. `SYS-PRE-CRYPTO-INGRESS-PROTECTION` (`source/SystemRequirements.md`) + `DEC-SIGNAL-PARITY-RATE-LIMITING` (`source/DecisionRegister.md`): codify Signal's two-tier model — destination-account inbound leaky buckets with zero per-sender-IP tracking on sealed-sender endpoints, and ephemeral dynamic-TTL leaky buckets keyed by `HMAC-SHA256(rotatingBootSalt, remoteIp)` on capability-less pre-auth endpoints (RH-003, RH-601).
  3. `DEP-INFRA-PREKEY-AVAILABILITY` (`source/Percolator.Infrastructure/Requirements.md`): align with Signal's dual anonymous (UAK/`GroupSendFullToken` with uniform `PermissionDenied` on UAK failure/missing-account) + authenticated pre-key fetch model and `(caller.device -> target.device)` `PRE_KEYS` leaky bucket (`6` burst, `10m`/permit) (RH-005, RH-103, RH-206).
  4. `DEP-INFRA-RELAY-DRAIN-TOKEN-DIGEST` (`source/Percolator.Infrastructure/Requirements.md`): extend hash-at-rest (and salted `HKDF-SHA256` evaluation per Signal `SaltedTokenHash`) to `DeliveryToken` (16B UAK) alongside `DrainToken`, plus client-chosen degenerate-secret rejection (RH-004).
  5. `DEP-INFRA-RELAY-MAILBOX-NOTIFICATION-BROKER` & `DEP-INFRA-MAILBOX-RETRIEVAL` (`source/Percolator.Infrastructure/Requirements.md`): replace multi-subscriber fanout per device with Signal's single-consumer-per-`(account, device)` displacement, `MaxDevicesPerAccount = 6`, `256` max unacknowledged envelope window, and immediate disconnect on unlink/rotation/delete (RH-201, RH-213).
  6. `INV-RELAY-PRIVACY-CLAMP` (`source/Percolator.Relay/Design.md`): extend hardcoded `Warning` floor to `Percolator.*` (excluding aggregate `RelayOpsSummaryLogger`) and prohibit any identifier-bearing log templates across relay components (RH-010).
  7. `DecisionRegister.md` (new DEC entry): account `owner_identity_id` is a **random 128-bit UUID** (`PublicIdentityId.New()`), **not** key-derived — ACI↔IK binding is enforced by `identity_key` persistence + pinning at `RegisterMailbox` claim, not by derivation (RH-203).
- [ ] Every ticket above links to evidence: code refs, test results (flood/pentest), and a
      closed or accepted-risk disposition.
- [ ] Re-run the inventory after changes: `grep -rn MapGrpcService` +
      `service` blocks in `source/Percolator.Infrastructure/Protos/`.
- [ ] Threat-model deltas feed back into `source/RiskRegister.md` (`HAZ-*` entries)
      and `source/DecisionRegister.md` (`DEC-*`) per repo convention.
