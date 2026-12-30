# Channel-Scoped Relay for File Transfer — Implementation Plan

> Status: DRAFT (pre-refinement). Refinement lenses are scaffolded below but not yet evaluated.

## Refinement Status Gate
- [x] Lens 1: Scope & Feature Slice Framing (Status: Approved)
- [x] Lens 2: Onion Architecture & Primitive Obsession (Status: Approved)
- [x] Lens 3: Threat Modeling & Security Posture (Status: Approved)
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design (Status: Approved)
- [x] Lens 5: Cross-Layer Infrastructure Alignment (Status: Approved)
- [x] Implementation Gate: UNLOCKED (All lenses approved — implementation authorized but not yet started)

---

## 1. Background & Defect Analysis

### 1.1 Observed failure

Clicking the paperclip in a Desktop chat → `ChatViewModel.SendFileAsync` → `FileTransferActionHandler.InitiateTransferAsync` → `GrpcSwarmTrackerClient.AnnounceAsync` throws:

```
System.InvalidOperationException: Cannot announce to the swarm tracker without a relay transfer credential.
   at Percolator.Infrastructure.Plugins.FileTransfer.GrpcSwarmTrackerClient.AnnounceAsync (GrpcSwarmTrackerClient.cs:76)
```

The exception escapes as an unhandled crash past `SendFileAsync`'s `DomainResult` handling — which itself only logs `result.Error.Description` via `_logger.LogWarning` (`ChatViewModel.cs`), so even a clean failure is silent in the UI.

### 1.2 Root causes (verified against source)

1. **`AllocateRelayRendezvousAsync` is an unimplemented stub.** `NetworkInterfaceEndpointDiscoveryPort.AllocateRelayRendezvousAsync` unconditionally returns `null` (`NetworkInterfaceEndpointDiscoveryPort.cs:114-120`). Therefore `FileTransferActionHandler.AcquireAnnounceCredentialAsync` returns `(null, null, null)` and `AnnounceAsync` runs with `relayEndpoint: null, credential: null`.

2. **The fallback in `AnnounceAsync` selects an arbitrary, mismatched registration** (`GrpcSwarmTrackerClient.cs:50-77`):
   - Exchange URI ← `registrations.FirstOrDefault().Endpoint` (line ~150)
   - Credential owner ← `registrations.SelectMany(r => r.Bindings).FirstOrDefault()` (line ~59)
   - `SqliteRelayRegistrationRepository.GetAllAsync` has **no ORDER BY** (`SqliteRelayRegistrationRepository.cs:37-51`), so "first" is arbitrary scan order.
   - Endpoint and binding owner can come from **different registrations and different personas** — e.g., a stale LAN-IP registration provides the endpoint while the binding belongs to the `127.0.0.1:5100` registration.
   - *Reviewer verdict: do not "fix" this fallback — delete it. The tracker client has neither `ChannelId` nor a persona argument, so ANY selection from `GetAllAsync()` can announce to the wrong exchange and borrow another persona's binding. Make `relayEndpoint` and `transferCredential` required and drop `IRelayRegistrationRepository`/`IRelayTransferCredentialClient` from `GrpcSwarmTrackerClient`.*

3. **Credential acquisition then fails** in `GrpcRelayTransferCredentialClient.GetTransferCredentialAsync` (`GrpcRelayProtocolClients.cs:565-604`):
   - `RELAY_NOT_LINKED` — no `RelayDirectoryEntry` with `Endpoint == credEndpoint && LinkedOwnerIdentityIds.Contains(owner)` (directory entries derive 1:1 from `RelayRegistration` rows — `RelayDirectoryService.ListAsync`).
   - `MAILBOX_BINDING_NOT_FOUND` — `GetMailboxTokensAsync` finds no binding for (owner, device, relayIdentity) (`RelayDirectoryService.cs:399-405`).
   - `TRANSFER_CREDENTIAL_FAILED` — `RpcException` from `GetTransferRelayCredential` (unreachable endpoint, drain-token rejection via relay-side `AuthenticateDeviceAsync`, rate limit).
   The `DomainError` is **swallowed** — `AnnounceAsync` only checks `credResult.IsSuccess`, so the real reason is lost.

4. **Sender and recipient can announce to different exchanges.** Both sides run the same arbitrary `First()` fallback independently → same `SwarmRendezvousId` on different trackers → swarm never forms → silent stall (the loud exception is the better outcome).

5. **The channel-relay trust anchor is unwired on ingress** — and becomes moot under this plan. `ValidatePeerEndpointAsync` passes `channelRelayEndpoint: null` to `TrustedEndpointValidator` (`FileTransferPayloadHandler.cs:102`), but its *only* call site is the `BlobDescriptor` URI check — which §1.2 #9b drops entirely. Post-fix: `ValidatePeerEndpointAsync` and the `_relayDirectory` dependency are removed from `FileTransferPayloadHandler` rather than re-wired.

6. **Unregister paths share the defect.** `FileTransferActionHandler` (`PauseTransferAsync` line 617, `StopSeedingAsync` line 771, `CancelTransferAsync` line 797) and `SwarmCoordinator` (lines ~169, ~196) call `UnregisterAsync` without an endpoint → same arbitrary `First()` exchange resolution.

7. **BLOCKER — populating `RelayRendezvous` silently forces RelayOnly and kills direct P2P.** Desktop registers `NetworkInterfaceEndpointDiscoveryPort` with **no `listenPort`** (`DesktopSessionServiceCollectionExtensions.cs:62-64`) → `DiscoverLocalCandidatesAsync` returns `[]` in ephemeral-ICE mode (`NetworkInterfaceEndpointDiscoveryPort.cs:36-42`) → sender `offer.DirectCandidates` is empty. The recipient then computes `relayOnlyActive = transportContext.RelayRendezvous != null && transportContext.DirectCandidates.Count == 0` (`FileTransferActionHandler.cs:489`). Today `RelayRendezvous` is always null so this is dead code — the moment the offer carries a descriptor, every Desktop transfer flips `relayOnlyActive` → skips recipient candidate discovery → sends `TransportRoutingPreference.RelayOnly` → `InitiateDirectConnectionAsync` short-circuits WebRTC into `InitiateRelayedTransferPipeAsync` (`TransferSessionRuntime.cs:416-424`). **Consequence: `offer.RelayRendezvous` must NOT be populated merely for announce addressing — it is a relay-only-mode signal.**

8. **`RelayRendezvousDescriptor` is dead weight on the wire.** `ITransferStreamPool.ConnectRelayPipeAsync` is never called outside test doubles — the real pipe flow is `InitiateRelayedTransferPipeAsync`, which generates a fresh `PipeRendezvousToken` per peer and sends it via `IceSignalKind.PipeRendezvous` with `PipeEndpointUri = handle.ExchangeEndpoint` (`TransferSessionRuntime.cs:477-492`). `RelayRendezvousDescriptor.Token` has no consumer.

9. **Cross-host dial mismatch breaks peer-supplied URIs in two more places.** Peers on the same relay *identity* may legitimately dial different endpoints (e.g., seeder `127.0.0.1:5100`, leecher `192.168.x.x:5100`):
   - **PipeRendezvous** (`TransferSessionRuntime.cs:357-391`): `ValidatePeerEndpointAsync(signal.PipeEndpointUri.Value, …, handle.ExchangeEndpoint)` runs **before** the dial (~371 vs ~384) and early-returns `BLOCKED_SSRF_ENDPOINT` — a sender-side `127.0.0.1` hint is loopback-blocked on a LAN recipient, so the pipe never even attempts to connect. Correct fix: when `handle.ExchangeEndpoint != null`, skip validating/using `signal.PipeEndpointUri` entirely and dial `handle.ExchangeEndpoint` (zero SSRF exposure — no peer-supplied URI is dialed). Keep validation as fallback only when `ExchangeEndpoint` is null.
   - **Remote manifest blobs** — gated twice, both wrong: `HandleOfferAsync` (~100-111) validates `offer.Manifest.BlobDescriptor.RelayEndpointUri` via `ValidatePeerEndpointAsync` **with a null channel anchor** → `127.0.0.1` descriptor `BlockedSsrf`-rejected on a LAN recipient *before* `ResolveManifestAsync` runs; then `BlobStorageService.DownloadBlobAsync` dials `reference.RelayEndpointUri` verbatim (`BlobStorageService.cs:206-214`). Fix: **drop the descriptor-URI validation entirely** (it is never dialed — a differing URI is a legitimate alternate dial hint for the same relay) and substitute the resolved channel-relay endpoint (`resolvedEndpoint.ToUri().ToString()`, the `percolator://host:port` form `RelayBlobClient`/`IPeerGrpcChannelFactory` consumes) into the `BlobReference` `FileTransferPayloadHandler` constructs. The descriptor's `BlobUri` field contents are ignored for transport; blob id + crypto params still come from it.

10. **`AcceptTransferAsync` corrupts session state on announce failure.** `session.AcceptTransfer` transitions to `InFlight`, files are pre-allocated, and `SaveSessionAsync` runs (lines 452-476) **before** `AcquireAnnounceCredentialAsync`/`AnnounceAsync` (lines 506-519). Failure leaves the session stuck `InFlight` → retry hits `Cannot accept transfer in state 'InFlight'` (line 415-416). (Announce must remain post-accept because `role` depends on `session.IsDownloadComplete` — set by `AcceptTransfer` — so the fix is resolve+credential *before* mutation, and cleanup-on-failure after.)

11. **`InitiateTransferAsync` leaks runtime/tracker state on blob-upload failure.** Announce (303) + `StartOrUpdateSessionAsync` (327) + `SaveSessionAsync` (325) all precede `UploadBlobAsync` (351); on upload failure it returns `Failure` with **no** `StopSessionAsync`/`MarkFailed` (contrast the `sendResult` path at 387-393 which does cleanup).

12. **Unhandled `RpcException` propagation.** `IDistributedTrackerPort.AnnounceAsync` returns `ValueTask<SwarmAnnounceResult>` and `UnregisterAsync` returns `ValueTask` — RPC failures (unreachable relay, `SwarmTracker` disabled, `PermissionDenied`) propagate unhandled into `ChatViewModel`. The runtime has best-effort wrappers (`UnregisterBestEffortAsync`, `WaitBoundedAsync`, `AnnounceSeederBestEffortAsync`); the handler call sites have none.

13. **A second, dormant arbitrary-relay mechanism already exists.** `Percolator.Application.Ports.IChannelRelayResolver` (`IBlobStoragePorts.cs:43-46`) → `ChannelRelayResolver` (`Plugins/BlobStorage/ChannelRelayResolver.cs`) — an in-memory `ConcurrentDictionary<ChannelId,Uri>` + `_defaultRelayEndpoint`, registered singleton (`InfrastructureServiceCollectionExtensions.cs:207`), used by `BlobStorageService` (line 83) and `TransportDispatcher` (line 460). **`RegisterRelayForChannel` is never invoked in production** → resolve returns `_defaultRelayEndpoint` = `null` → every `UploadBlobAsync` fails `CHANNEL_RELAY_UNAVAILABLE` — affecting >48KB manifests **and** all chat attachments, not just transfers. *Reviewer verdict (adopted):* fix `ChannelRelayResolver` in this same slice — keep `_channelRelayMap` as an override (existing unit tests keep passing), then fall back to the shared `IChannelRepository` → `RelayIdentityId` → `IRelayRegistrationRepository.GetByIdAsync` → `Endpoint` → `channel.RelayEndpoint` → `_defaultRelayEndpoint` chain. Both repos are singletons (`SqliteServiceCollectionExtensions.cs`) — no captive-dep issue.

### 1.3 Privacy impact

- Announcing a `SwarmRendezvousId` + `EphemeralSwarmPeerId` to a relay that is not the conversation's exchange leaks transfer existence + timing metadata to an unrelated operator — contrary to the documented `#relay-privacy` invariant (`Percolator.Apps.FileTransfer/Design.md` line 32).
- Fetching a credential under another persona's binding links personas at the relay.
- Chat is unaffected because chat egress resolves the relay through the channel (`TransportDispatcher` uses `route.RelayEndpoint`), while file transfer ignores the channel entirely.

---

## 2. Existing Infrastructure (verified — the mechanism was designed, not wired)

- **Channels are relay-anchored**: `DirectChannel.RelayEndpoint`/`RelayIdentityId`, `GroupChannel` same; `DirectChannel.Activate` *requires* a `RelayEndpoint` (`MISSING_RELAY_ENDPOINT`, `DirectChannel.cs:110-127`).
- **Canonical vs. dial hint**: `RelayIdentityId` is the *canonical* relay reference — "derived from the relay's pinned signing key" and scopes `ChannelId.DeterministicForDirect`; `RelayEndpoint` is explicitly "a network dial hint only and is never used for equality, lookup, or storage keys" (`DirectChannel.cs:20-27`, `GroupChannel.cs:28-34`). `GroupChannel.CreateGenesis` permits **both** to be null (`GroupChannel.cs:76-95`), and `DirectChannel.Activate` requires only `RelayEndpoint` — so `RelayIdentityId` may be null even on direct channels → resolver result must type it `PublicIdentityId?`.
- **Registration dedup semantics**: `SqliteRelayRegistrationRepository.SaveAsync` matches on `RelayIdentityId`, not `Endpoint` (`SqliteRelayRegistrationRepository.cs:90-95`) — one row per relay identity; `Endpoint` is last-write-wins. Resolution via step 1 is deterministic and returns the most recently registered dial address.
- **Resolution precedent**: `ChatPayloadHandler.GetChannelRelayEndpointAsync(channelId)` → `IChannelRepository.GetDirectByIdAsync`/`GetGroupByIdAsync` → `channel.RelayEndpoint` (`ChatPayloadHandler.cs:138-148`) — reads the *dial hint*; for transfer coordination the registration-backed endpoint is preferable.
- **Explicit-endpoint precedents in the same subsystem**: `TransferSessionRuntime.AnnounceSeederBestEffortAsync` (line 1588-1626) already calls `AnnounceAsync` with `handle.ExchangeEndpoint` + a credential fetched for the acting owner — the shape we want everywhere. `UnregisterBestEffortAsync`/`WaitBoundedAsync` are the best-effort teardown patterns to mirror.
- **Wire contract already carries a rendezvous field**: `FileTransferOfferPayload.RelayRendezvous` round-trips through `ProtobufPayloadSerializer` and lands in the recipient's `TransferSessionTransportContext` (persisted via `SqliteTransferSessionTransportStore`), BUT see §1.2 #7/#8 — populating it has unintended semantics and its `Token` is dead.
- **Descriptor token is a local nonce**: `ExchangeTransferPipeEndpoint` validates `RelayTransferCredential` and joins pipes by the 32-byte `RendezvousToken` — no pre-authorization (`ExchangeTransferPipeEndpoint.cs:62-89`).
- **Announce result flows correctly downstream**: `SwarmAnnounceResult.ExchangeEndpoint` → session handle → pipes + unregister (`TransferSessionRuntime.cs:484, 1539, 1793`).
- **Credential acquisition is already persona-scoped** (`FileTransferActionHandler.cs:824-848`): `GetTransferCredentialAsync(endpoint, ownerIdentityId)`. The `AcquireAnnounceCredentialAsync` wrapper is deleted — its `(RelayEndpoint?, RelayTransferCredential?, DomainError?)` nullable triplet dissolves into two sequential `DomainResult` steps (lookup → credential).
- **Ingress has full channel context**: `HandleOfferAsync(context.ChannelId, …)` (`FileTransferPayloadHandler.cs:70`) and `transportContext.ChannelId` is populated at ~352. `HandleAcceptAsync` likewise gets `context.ChannelId` (line 71).
- **UX surfacing is a one-liner**: `IToastService` is already injected in `ChatViewModel` (line 68) and used for message-send failures (`_toastService.Show(…, ToastKind.Error)` at 728/734 with a defensive try/catch at ~734). `BlobReference` is a `sealed record` — constructed fresh in `FileTransferPayloadHandler` (~205), so the resolved channel-relay URI can be passed directly, no `with`-rewrite needed.
- **Simulator shares the fix**: `PersonaNodeFacade` resolves the same `IFileTransferActionHandler` (lines 634-750) — one handler fix covers Desktop + sim peers; the new resolver port must also be registered in the Simulator's DI composition.
- **`BlobDownloadRequest` has no `ChannelId`** (`BlobTransferModels.cs:23`) — channel context for manifest download must be supplied by the caller (`FileTransferPayloadHandler` has `channelId`), not the request model.
- **Channel context is available and persisted everywhere needed**: `InitiateTransferAsync(channelId)`; `AcceptTransferAsync`/`ResumeTransferAsync`/Pause/StopSeeding/Cancel via `transportContext.ChannelId` (persisted — `FileTransferEntities.cs:72`, `SqliteTransferSessionTransportStore.cs:44,122`). No schema change needed for unregister resolution.
- **Name collision to avoid**: `IChannelRelayResolver` is taken (`Percolator.Application.Ports`) — see §1.2 #13.
- Assembly reachability: `Apps.FileTransfer` → `Percolator.PluginSdk` → `Percolator.Domain` (contains `IChannelRepository`, `IRelayRegistrationRepository`). Both repos are registered singletons — no captive-dependency issue.

---

## 3. Proposed Design (subject to lens review)

**The channel's relay (canonical `RelayIdentityId` → current registration `Endpoint`) is authoritative for the entire transfer coordination surface**: swarm announce target, transfer-credential endpoint, pipe endpoint, and unregister target. **All endpoints are resolved locally — never dial a peer-supplied URI for tracker or pipe purposes.**

Key semantic: swarm state lives in the relay's `InMemorySwarmTrackerRegistry` — per relay *instance*, keyed by `SwarmRendezvousId`. What matters is hitting the **same relay identity**; each peer legitimately dials its own endpoint for it (127.0.0.1 vs LAN IP). Peer-supplied URIs (`offer.RelayRendezvous`, `signal.PipeEndpointUri`, `blob.RelayEndpointUri`) are hints/metadata at most — local resolution wins.

### 3.1 Resolution precedence (single resolver port)

**Lens-1 placement decision**: `IChannelRelayLookup` in `Percolator.Domain.Channels.Ports` (next to `IChannelRepository`). Rationale: `Apps.FileTransfer` references only `PluginSdk` + `Apps.FileTransfer.Domain` → `Domain` — `Percolator.Application.Ports` is unreachable from the handlers; both repos it wraps already live in `Percolator.Domain.*.Ports`; Infrastructure (`ChannelRelayResolver`) and `Percolator.Application` (`BlobStorageService`) both reach `Domain`. **Not** `IChannelRelayResolver` — taken (`Percolator.Application.Ports`, `IBlobStoragePorts.cs:43`).

`ChannelId → DomainResult<RelayEndpoint>` — **Lens-2 simplification**: no consumer needs `RelayIdentityId` (credential call takes endpoint+owner; substitution takes endpoint; resolver takes endpoint) — the nullable-identity record was unused surface; precedence stays internal to the impl.

1. `channel.RelayIdentityId` present → `IRelayRegistrationRepository.GetByIdAsync(id)` → `registration.Endpoint` (current, validated dial address).
2. Else `channel.RelayEndpoint` (stored dial hint).
3. Else → `DomainResult` failure `CHANNEL_RELAY_UNAVAILABLE` — channel-domain code (matches `DirectChannel`'s `MISSING_RELAY_ENDPOINT` convention and the existing `BlobStorageService` error), **never** an arbitrary relay.

### 3.2 Flow changes

- **Initiate (sender) — step order**: `resolve → credential → upload (manifestDist) → announce → persist → runtime → send`. Credential acquisition *before* upload avoids encrypting/uploading a >48KB manifest when the channel isn't linked; upload *before* announce prevents leaking tracker/runtime state on upload failure (fixes §1.2 #11). `offer.RelayRendezvous` stays **null** for `DirectPreferred` transfers (populating it = relay-only-mode signal per §1.2 #7; its `Token` has no consumer per §1.2 #8; if explicit relay-only mode is needed later, model it as an explicit routing flag rather than inferring from `RelayRendezvous != null`).
- **Accept (recipient)**: resolve endpoint via `transportContext.ChannelId` **before** `session.AcceptTransfer`/`SaveSessionAsync`; acquire recipient-persona credential; announce after state mutation (role needs `IsDownloadComplete`), with cleanup-on-failure mirroring the `sendResult` path (StopSession + MarkFailed).
- **Resume**: same resolution via `transportContext.ChannelId`.
- **Unregister**: resolved endpoint — `transportContext.ChannelId` → resolver for inactive-runtime paths; `handle.ExchangeEndpoint` threaded into `SwarmCoordinator` for active-runtime paths. Best-effort semantics (catch, don't propagate).
- **`AnnounceAsync`/`UnregisterAsync` signatures**: `IDistributedTrackerPort` returns `DomainResult`-wrapped outcomes (`ValueTask<DomainResult<SwarmAnnounceResult>>`, `ValueTask<DomainResult>`); endpoint + credential become required; the registration/binding fallback and the two repo dependencies are removed from `GrpcSwarmTrackerClient`. `RpcException` converts to `DomainError`; missing credential → explicit `DomainError` — no `InvalidOperationException`.
- **PipeRendezvous inbound**: when `handle.ExchangeEndpoint != null`, **skip validating/using `signal.PipeEndpointUri` entirely and dial `handle.ExchangeEndpoint`** — zero SSRF exposure (no peer-supplied URI is dialed). Keep validate+dial of the peer URI only as fallback when `ExchangeEndpoint` is null (fixes §1.2 #9a; the current validation order kills cross-host pipes before the dial is reached).
- **Manifest blob ingress**: `HandleOfferAsync` **drops** the `BlobDescriptor.RelayEndpointUri` `ValidatePeerEndpointAsync` block (never dialed → nothing to SSRF-guard; a differing URI is a legitimate alternate dial hint), and `ResolveManifestAsync` substitutes the resolved channel-relay endpoint URI into the constructed `BlobReference` — never dial the peer-supplied URI (fixes §1.2 #9b). Edge: if a hostile/buggy sender's descriptor names a *different* relay identity, substitution still fetches from the channel relay → clean blob-not-found failure — safe default.
- **Blob upload ordering**: hoist `manifestDist` computation (serialize + `UploadBlobAsync`) **above** `AnnounceAsync` — it depends only on `manifest`/`channelId`, so upload failure returns before any external state exists; announce→save→runtime→send order and existing send-failure cleanup are preserved (fixes §1.2 #11). (Folded into the Initiate step order above.)
- **`ChannelRelayResolver` unified fix** (reviewer-adopted): keep `_channelRelayMap` as an override (unit tests keep passing), then fall back to `IChannelRepository` → `RelayIdentityId` → `GetByIdAsync` → `Endpoint` → `channel.RelayEndpoint` → `_defaultRelayEndpoint`. Fixes manifest upload **and** chat attachments with no new surface (fixes §1.2 #13).
- **UI surfacing** (reviewer-adopted): `SendFileAsync`/`AcceptTransferAsync` → `_toastService.Show(…, ToastKind.Error)` on `result.IsFailure` + defensive try/catch mirroring `SendMessageAsync`; keep full `result.Error.Code`/`Description` in `LogWarning`.

### 3.3 Scope boundaries (Lens 1)

**In scope** — everything required for the reported crash + its privacy defect class:
- Channel-scoped relay resolution (new `IChannelRelayLookup`) driving: swarm announce target, transfer-credential endpoint, unregister targets, inbound pipe dial target, manifest blob upload + download endpoints.
- `ChannelRelayResolver` fallback-chain fix — **required**, not scope creep: `UploadBlobAsync` for >48KB manifests cannot work without it (`CHANNEL_RELAY_UNAVAILABLE`); attachment-upload benefit is a free side-effect of the shared chain.
- `DomainResult` propagation + toast surfacing — completes the failure story the original crash exposed (was an unhandled `InvalidOperationException` and silent `LogWarning`).
- Signature hardening (`required` endpoint/credential params, non-nullable unregister endpoint) — compile-time enforcement replacing the deleted runtime fallback.
- Dead-code removal enabled *by* the fix: `ValidatePeerEndpointAsync`+`IRelayDirectory` in `FileTransferPayloadHandler`; `AllocateRelayRendezvousAsync`; `GrpcSwarmTrackerClient`'s repo deps.

**Out of scope** — explicitly deferred:
- Excision of `ConnectRelayPipeAsync`/`RelayPipeToken`/`RelayRendezvousDescriptor` — left dormant (no wire or behavior change); a separate excision review.
- Explicit relay-only transfer mode (future routing-flag feature, not descriptor inference).
- Announce-less P2P fallback for relay-less channels — fail-fast `CHANNEL_RELAY_UNAVAILABLE` instead.
- `BlobStorageService.DownloadBlobAsync` internals — unchanged; URI substitution happens at the `FileTransferPayloadHandler` call site. Chat-attachment downloads untouched.
- `TransportDispatcher` — benefits via fixed `ChannelRelayResolver`; the only edit is the mechanical `RelayEndpoint.FromUri` drop from the `RelayEndpoint?` retype (Lens 2).
- Relay-side code, proto changes, schema changes.
- `relayOnlyActive` predicate semantics — unchanged (descriptor stays null → predicate inert).

---

## 4. Change List by File

| File | Change |
|---|---|
| `Percolator.Domain/Channels/Ports/` — **new** `IChannelRelayLookup` + Infra impl (`Percolator.Infrastructure/Channels/ChannelRelayLookup.cs`) | `ChannelId → DomainResult<RelayEndpoint>` with §3.1 precedence; `CHANNEL_RELAY_UNAVAILABLE` on all-miss. Adapter over `IChannelRepository` + `IRelayRegistrationRepository`; consumed by `FileTransferActionHandler`, `FileTransferPayloadHandler`, `ChannelRelayResolver`. |
| `Ports/IDistributedTrackerPort.cs` | `AnnounceAsync`/`UnregisterAsync` → `DomainResult` return; `relayEndpoint`+`transferCredential` required on announce; `relayEndpoint` made **non-nullable** on `UnregisterAsync` too (compile-time migration of every caller instead of runtime `First()` fallback). Ripple: all callers + test doubles. |
| `GrpcSwarmTrackerClient.cs` | **Delete** `IRelayRegistrationRepository`/`IRelayTransferCredentialClient` deps and the `First()`/`SelectMany` fallback; map `RpcException` → `DomainError`; surface credential-acquisition error detail to callers. |
| `Ports/INetworkEndpointDiscoveryPort.cs` + `NetworkInterfaceEndpointDiscoveryPort.cs` | **Delete** `AllocateRelayRendezvousAsync` — relay resolution does not belong on a NIC-enumeration adapter. Ripple: `FileTransferActionHandler`, test doubles. |
| `FileTransferActionHandler.cs` | Inject `IChannelRelayLookup`; Initiate order: resolve → credential → `manifestDist` upload → announce → persist → runtime → send; Accept: resolve+credential **before** state mutation, announce after persist w/ StopSession+MarkFailed on failure; Resume via `transportContext.ChannelId`; unregister sites pass resolved endpoint; all RPC failures → `DomainResult`. **Delete `AcquireAnnounceCredentialAsync`** — its `(RelayEndpoint?, RelayTransferCredential?, DomainError?)` nullable triplet dissolves into two sequential `DomainResult` steps. |
| `FileTransferPayloadHandler.cs` | Inject `IChannelRelayLookup`; `HandleOfferAsync`: drop the `BlobDescriptor` URI validation block; `ResolveManifestAsync`: substitute resolved endpoint URI into constructed `BlobReference`; **remove `ValidatePeerEndpointAsync` + the `IRelayDirectory` dependency** (dead once the block is gone — line 102 is its only call site). |
| `TransferSessionRuntime.cs` | Inbound `PipeRendezvous`: when `handle.ExchangeEndpoint != null`, skip `ValidatePeerEndpointAsync` on `signal.PipeEndpointUri` and dial `handle.ExchangeEndpoint` directly; keep peer-URI validate+dial only when `ExchangeEndpoint` is null. |
| `SwarmCoordinator.cs` | `EvaluateSeedingRetentionAsync`/`CheckSeedRatioCompletionAsync` gain a `RelayEndpoint exchangeEndpoint` param; callers supply `handle.ExchangeEndpoint`; unregister becomes best-effort. |
| `IChannelRelayResolver` port (`IBlobStoragePorts.cs:43`) + `ChannelRelayResolver.cs` | **Retype `Uri?` → `RelayEndpoint?`** (Lens 2 — both callers immediately re-parse; kills the `ToUri`/`Create`/`FromUri` round-trip): `ResolveRelayForChannelAsync → ValueTask<RelayEndpoint?>`, `RegisterRelayForChannel(ChannelId, RelayEndpoint)`, map `ConcurrentDictionary<ChannelId, RelayEndpoint>`, `_defaultRelayEndpoint` → `RelayEndpoint?`. Inject `IChannelRelayLookup`; chain: map override → lookup → `_defaultRelayEndpoint`. Fixes `UploadBlobAsync` for manifests + attachments. |
| `BlobStorageService.cs` / `TransportDispatcher.cs` | Drop the `RelayEndpoint.Create(relayUri.ToString())` / `RelayEndpoint.FromUri(relayUri)` re-parses — resolver now returns `RelayEndpoint` directly (`BlobStorageService` passes `endpoint.ToUri()` at the `RelayBlobClient` boundary). |
| `Percolator.Simulator` DI composition | Register the new resolver port so `IFileTransferActionHandler` resolves for sim personas. |
| `ChatViewModel.SendFileAsync` (+ Accept) | `_toastService.Show(…, ToastKind.Error)` on `result.IsFailure` + defensive try/catch mirroring `SendMessageAsync`; keep `LogWarning` with full error detail. |

---

## 5. Open Design Questions (with reviewer-proposed answers)

- **Port shape** → *Resolved (Lenses 1-2)*: **one shared lookup port** — `IChannelRelayLookup` in `Percolator.Domain.Channels.Ports` returning `DomainResult<RelayEndpoint>` (Lens 2 dropped the `RelayIdentityId` member — zero consumers; can be added later if diagnostics need it). Impl in `Percolator.Infrastructure/Channels/` over `IChannelRepository` + `IRelayRegistrationRepository`. Consumers: `FileTransferActionHandler`, `FileTransferPayloadHandler`, `ChannelRelayResolver`. `Percolator.Application.Ports` rejected — unreachable from `Apps.FileTransfer`. No write-capable repo injection into handlers; repos are singletons.
- **Resolver semantics** → *Resolved (Lens 1)*: §3.1 three-step precedence (identity→registration endpoint → dial hint → `CHANNEL_RELAY_UNAVAILABLE` error). Never arbitrary.
- **`IChannelRelayResolver` `Uri?` contract** → *Resolved (Lens 2)*: retype to `RelayEndpoint?` — eliminates the primitive-obsession round-trip at both call sites; `RegisterRelayForChannel` + map follow the same type. Ripple: `ChannelRelayResolverTests`, `BlobStorageServiceTests` doubles.
- **`AcquireAnnounceCredentialAsync`** → *Resolved (Lens 2)*: delete — nullable triplet dissolves into two `DomainResult` steps (lookup → credential).
- **`AllocateRelayRendezvousAsync` fate** → *Proposed*: delete.
- **Recipient enforcement** → *Proposed*: always announce to recipient's own resolved channel relay; no string-equality on `offer.RelayRendezvous.EndpointUri`; never dial peer-supplied announce URIs.
- **Unregister persistence** → *Proposed*: no schema change — `transportContext.ChannelId` is persisted; resolve through it.
- **`offer.RelayRendezvous` on the wire** → *Resolved (reviewer + user)*: leave `offer.RelayRendezvous = null` for normal transfers; if explicit relay-only mode is needed later, model it as an explicit routing flag rather than inferring from `RelayRendezvous != null`. No users → no wire-compat constraint; the proto field may be left reserved or excised in a follow-up. `ConnectRelayPipeAsync`/`RelayPipeToken`/`RelayRendezvousDescriptor` remain dormant — flag for excision review.
- **Dormant `IChannelRelayResolver`/`ChannelRelayResolver`** → *Resolved (reviewer)*: fix in-place in this slice — keep the in-memory map as override, add the shared channel→identity→registration→hint fallback chain (see §3.2). One unified lookup covers manifest upload, chat attachments, and `TransportDispatcher` fallback. `BlobDownloadRequest` stays `ChannelId`-less — download-side channel context comes from the caller, not the model.
- **Announce-less relay-less fallback** → *Resolved*: out of scope. Channels with no relay anchor fail fast via `CHANNEL_RELAY_UNAVAILABLE` (chat egress couldn't reach such a peer anyway).
- **No backward compat required** → *Resolved (user)*: no users exist — no migrations, no stale-persisted-context handling, no wire-compat preservation needed. Pre-fix persisted transport contexts may fail cleanly on resume.
- **`AnnounceSeederBestEffortAsync` signature** → mechanical ripple of the `DomainResult` return change.

---

## 6. Threat Model (Lens 3)

**Net posture: strictly improved.** Every coordination dial (announce, credential, pipe, blob, unregister) resolves locally from the channel's canonical relay identity; peer-supplied URIs are never dialed whenever a locally resolved endpoint exists — SSRF safety is by construction, not by validation.

- **Endpoint/route privacy**: announce goes only to the conversation's exchange — eliminates the arbitrary-relay metadata leak (#relay-privacy invariant, `Design.md:32`) and the cross-persona credential-borrowing channel (deleted `First()` fallback). Credentials stay persona-scoped: sender ↔ sender persona, leecher ↔ leecher persona.
- **Anti-impersonation**: announce requires a `RelayTransferCredential` minted by the relay for the acting persona's authenticated mailbox binding — now *required* on the port (was optional). Ingress `context.SenderIdentityId` envelope-vs-payload checks unchanged.
- **Preserved crypto invariants**: PipeRendezvous DTLS fingerprint pinning (`FixedTimeEquals` vs session-pinned cert, `TransferSessionRuntime.cs:~357`) runs before and independent of the removed URI validation. Blob integrity: AEAD `DecryptStreamAsync` with descriptor keys fails on forged content; `CiphertextSha256`/`BlobId` bind the manifest to the offer's Merkle root.
- **Resource starvation**: no new remote endpoints or RPCs; manifest download bounded by `IngressTransferOfferValidator.MaxRemoteManifestBlobBytes` (8 MB — tighter than the 100 MB `RelayBlobClient` upload ceiling); relay-side credential rate limits unchanged; lookup is local DB reads only.
- **SSRF / hostile-redirect elimination**: previously a malicious sender could steer the recipient's dials via `signal.PipeEndpointUri`/`BlobDescriptor.RelayEndpointUri` (guarded only by linked-relay validation). Post-fix, the only dialed coordination endpoints are locally resolved. Residual: the `handle.ExchangeEndpoint == null` fallback keeps the existing validate+dial of `signal.PipeEndpointUri` (nearly unreachable — announce is mandatory before runtime start).
- **Temporal correlation**: no new identifiers introduced; `SwarmRendezvousId`/`EphemeralSwarmPeerId`/`PipeRendezvousToken` remain CSPRNG nonces per `INV-STANDARD-CRYPTO-ONLY`. `offer.RelayRendezvous` unpopulated → less on-wire metadata.
- **IP-disclosure consent**: `relayOnlyActive` must not flip on announce addressing (§1.2 #7) — forced relay-only changes the IP-exposure profile the user consented to in the send dialog; descriptor stays null for `DirectPreferred` transfers.
- **Admission gating**: unchanged relay-side gates (`AuthenticateDeviceAsync` drain-token check, `SwarmTracker`/`TransferPipe` feature flags). The `EvaluateRelay` blocklist still applies to `offer.RelayRendezvous`; `TrustedEndpointValidator` remains in use in `ChatPayloadHandler` (profile/avatar endpoints) and in the `ExchangeEndpoint == null` PipeRendezvous fallback — PipeRendezvous is its only call site in `TransferSessionRuntime`.

## 7. Test Plan (Lens 4)

Behavioral contracts only — assert outcomes/state/returned errors and fake-port *captured arguments* (endpoint/role), never mock counts or private internals.

**`IChannelRelayLookup` impl (new)**
- Precedence matrix: identity+registration → registration `Endpoint`; identity but no registration → `channel.RelayEndpoint`; no identity → `channel.RelayEndpoint`; neither → `CHANNEL_RELAY_UNAVAILABLE`; channel missing → `CHANNEL_RELAY_UNAVAILABLE` — exercised for **both** `GetDirectByIdAsync` and `GetGroupByIdAsync` branches.

**`ChannelRelayResolver` (retyped `RelayEndpoint?`)**
- Map override wins (registration not consulted); unregistered channel → lookup chain; lookup failure → `_defaultRelayEndpoint`; all-miss → null.

**`GrpcSwarmTrackerClient` (updated)**
- Null-arg contract: `relayEndpoint`/`transferCredential` are non-nullable → `null!` throws `ArgumentNullException` (programmer error, `ArgumentNullException.ThrowIfNull` — codebase convention); **operational** failures return `DomainResult.Failure`: empty/malformed base64 `credential.Token` (`FormatException` from `Convert.FromBase64String` mapped), `RpcException` from announce/unregister — assert `IsFailure` + error presence, not message text.
- No `IRelayRegistrationRepository`/`IRelayTransferCredentialClient` dependency — compile-enforced.

**`FileTransferActionHandler` (updated)**
- **Regression for the original bug**: two registrations on different endpoints (loopback + LAN-IP) → fake tracker captures announce → asserts the *channel-resolved* endpoint and the *sender persona's* credential owner.
- Initiate ordering: blob-upload failure → `DomainResult` failure AND fake tracker captured **zero** announces AND runtime not started (assert persisted session state absent/`Offered`-only, not `Times.Never` — fake returns observable state).
- Accept matrix: credential-failure → session stays `PendingConsent`; announce-failure post-accept → session `Failed` + runtime stopped; success → `InFlight`/`Completed`; `IsDownloadComplete` → announce role `Seeder`, else `Leecher`.
- Resume: resolves via persisted `transportContext.ChannelId` → captured announce endpoint = channel relay.
- Unregister paths (Pause/StopSeeding/Cancel): captured endpoint = channel relay; tracker failure → local operation still completes (fault tolerance — session ends `Paused`/`Completed`/`Cancelled` as applicable).
- `relayOnlyActive` regression: offer without descriptor → recipient discovers local candidates → `DirectPreferred` in accept payload (`AcceptTransferAsync`).

**`TransferSessionRuntime` PipeRendezvous (updated)**
- Mismatched `signal.PipeEndpointUri` (same relay identity, different dial address) + non-null `handle.ExchangeEndpoint` → connects via `handle.ExchangeEndpoint` (captured dial target).
- `ExchangeEndpoint == null` → legacy validate+dial path preserved (existing SSRF tests keep passing).
- DTLS fingerprint mismatch → still rejected (invariant preserved).

**`SwarmCoordinator` (updated)**
- `EvaluateSeedingRetentionAsync`/`CheckSeedRatioCompletionAsync` with supplied `exchangeEndpoint` → captured unregister endpoint = supplied endpoint; tracker failure → teardown completes, no exception escapes (best-effort semantics).

**`FileTransferPayloadHandler` (updated)**
- `BlobDescriptor.RelayEndpointUri` pointing elsewhere → offer still accepted; constructed `BlobReference` carries the *resolved* endpoint; blob id/crypto fields honored.

**Ripples (updated, not new)**
- `TestDoubles.cs` fakes for `INetworkEndpointDiscoveryPort`/`IDistributedTrackerPort`; `ChannelRelayResolverTests`/`BlobStorageServiceTests`/`TransportDispatcherTests.cs:106` `StubChannelRelayResolver` for the `RelayEndpoint?` retype.

**E2E (manual)**: Desktop ↔ Simulator persona over the WSL relay — the original repro (paperclip → send → transfer proceeds) plus LAN-IP/loopback mixed registrations.

## 8. Infrastructure Alignment (Lens 5)

**Port → adapter parity:**

| Port | Adapter | DI registration |
|---|---|---|
| `IChannelRelayLookup` (new) | `Percolator.Infrastructure/Channels/ChannelRelayLookup.cs` over `IChannelRepository` + `IRelayRegistrationRepository` | `TryAddSingleton` in **`SqliteServiceCollectionExtensions`** alongside `IRelayRegistrationRepository` (line 211) / `IChannelRepository` (line 235) — where its deps live; shared by Desktop, Simulator, `TestPersonaNode` |
| `IDistributedTrackerPort` (reworked) | `GrpcSwarmTrackerClient` | existing — `SqliteServiceCollectionExtensions` (`AddFileTransferInfrastructure`); ctor dep removal is DI-transparent |
| `INetworkEndpointDiscoveryPort` (shrinks) | `NetworkInterfaceEndpointDiscoveryPort` | existing — `DesktopSessionServiceCollectionExtensions.cs:62`; `AllocateRelayRendezvousAsync` removal only |
| `IChannelRelayResolver` (retyped) | `ChannelRelayResolver` | existing — `InfrastructureServiceCollectionExtensions.cs:207`; ctor `ChannelRelayResolver(IChannelRelayLookup? lookup = null, RelayEndpoint? defaultRelayEndpoint = null)` — optional params let standalone `AddBlobStorageInfrastructure()` compositions (e.g. `RelayBlobClientTests.cs:~180`, which registers only stub repos) resolve `lookup = null` cleanly; `[ActivatorUtilitiesConstructor]` only if an additional test ctor is kept (`RelayBlobClient.cs:~28` pattern) |

**DI ripples** — `FileTransferActionHandler`/`FileTransferPayloadHandler` are `AddScoped` in `AddFileTransferApp` → ctor changes resolve automatically (payload handler loses `IRelayDirectory`, gains `IChannelRelayLookup`). `GrpcSwarmTrackerClient` loses `IRelayRegistrationRepository`+`IRelayTransferCredentialClient` ctor params. Simulator + `TestPersonaNode` (`ApplicationIntegrationTests`) compose via the same shared extensions → registration is automatic; `AddFileTransferApp_..._AndPassesValidateScopes` (`TransferSessionRuntimeTests.cs:649`) will catch any missed registration.

**Proto / wire**: zero changes. `offer.RelayRendezvous` stays on the wire unpopulated; `signal.PipeEndpointUri` still sent (sender populates it with `handle.ExchangeEndpoint`), ignored by recipient post-fix. Field removal deferred to the excision review — no compat constraint but zero benefit in-slice.

**Schema**: zero changes. `transportContext.ChannelId` already persisted (`FileTransferEntities.cs:72`); dormant `RelayEndpointUri`/`RelayPipeToken` columns retained — excision candidates, not churned here.

**Pruning/cleanup**: nothing new accumulates — `_channelRelayMap` is in-memory; lookup adds no state.

**In-slice excisions**: `AllocateRelayRendezvousAsync` (port + impl + doubles), `FileTransferPayloadHandler.ValidatePeerEndpointAsync` + `IRelayDirectory` dep, `GrpcSwarmTrackerClient` repo deps + `First()` fallback, `FileTransferActionHandler.AcquireAnnounceCredentialAsync`.

**Relay-side requirements**: unchanged — `SwarmTracker`/`TransferPipe` default on via `PERCOLATOR_RELAY__FEATURES=All` (`ServeEnvBinder.cs:54,169`); simulator-hosted exchanges default `All`.

**Tolerated wart (out of scope)**: `BlobReference.RelayEndpointUri` stays `string` — cross-feature PluginSdk contract; re-typing ripples to proto/entities.

## 9. Implementation Notes

- **No users / no back-compat**: no migrations, wire-compat preservation, or stale-context handling required. Proto fields may be left reserved or excised freely; pre-fix persisted sessions may fail cleanly on resume.
- **Parallelization** (subagents/worktrees available): the change list partitions cleanly —
  - *Track A (ports + infra)*: `IChannelRelayLookup` (Domain), infra impl, `IChannelRelayResolver` `RelayEndpoint?` retype + `ChannelRelayResolver` rewire + `BlobStorageService.cs`/`TransportDispatcher.cs` call-site updates (lockstep — compile boundary), `IDistributedTrackerPort`/`GrpcSwarmTrackerClient` rework, `INetworkEndpointDiscoveryPort` deletion.
  - *Track B (orchestration)*: `FileTransferActionHandler`, `SwarmCoordinator`, `TransferSessionRuntime`.
  - *Track C (ingress + UX)*: `FileTransferPayloadHandler`, `ChatViewModel` toast, Simulator DI.
  - Track A lands first (ports consumed by B/C); B and C are independent.
