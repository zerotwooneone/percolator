# Simulator Avatar Retrieval — Implementation Plan

**Status**: `⬜ Tickets refined — pending review gate`
**Worktree**: `percolator\sim-avatars` (branch `sim-avatars`, cut from `beff5a46`)
**Owner**: TBD — merged to `main` ONLY with explicit user approval.

## Intent

Surface retrieved peer profile pictures in the Simulator UI. The production pipeline is already
end-to-end, INCLUDING local persistence of downloaded avatar ciphertext in `LocalFileChunkStore`.
The remaining gaps are (a) no read model exposes avatar bytes to hosts, (b) the Simulator has no
avatar surface for remote peers, and (c) `ChatPayloadHandler` downloads avatar blobs without the
endpoint-trust gate the group-roster path applies.

## Current State (verified on `sim-avatars`)

**Pipeline that already works:**
- Publish: `ProfileSyncWorkflow` encrypts avatar PNG via `IBlobCryptoService.EncryptAndPackageAsync`,
  uploads the blind blob, and stores `BlobReference` in `ProfileMetadata` (`avatar_bytes` /
  `avatar_reference` in `profile.proto`). `SimulatedPersonaHost` uploads its identicon as a blind
  avatar blob at revision 1.
- Retrieve: `ChatPayloadHandler` (`ChatPayloadHandler.cs:388-398`, 1:1 ProfileCapability) and
  `GroupRosterProfileSyncService` (`GroupRosterProfileSyncService.cs:193-230`, group rosters)
  decrypt `ProfileMetadata`, persist `PeerProfileRecord` + `PeerProfileSourceSnapshot`, and call
  `IBlobStorageService.DownloadBlobAsync` for `AvatarReference`.
- **Downloaded ciphertext is already persisted**: `BlobStorageService.DownloadBlobAsync`
  (`BlobStorageService.cs:199-223`) fast-paths through `ILocalChunkStore` and saves every fetched
  ciphertext blob via `_localChunkStore.SaveBlobAsync`. `LocalFileChunkStore`
  (`Infrastructure/Plugins/BlobStorage/LocalFileChunkStore.cs`) is a durable file-backed cache
  keyed by content-hash `BlobId`, registered singleton in
  `InfrastructureServiceCollectionExtensions.cs:432`. The integration harness already consumes this
  read-side pattern (`DirectChatScenarioDriver.cs:323-339`: `IsCachedLocally` → `DownloadBlobAsync`
  → stream → bytes).
- `BlobDownloadResult` (`BlobTransferModels.cs:27-30`) is `(Stream ContentStream, string MimeType,
  long ContentLength)` — plaintext is a stream, not `byte[]`.

**Corrections to the original plan draft:**
1. ~~"Blob-downloaded bytes are discarded"~~ — false. The decrypted *stream* is discarded, but the
   ciphertext is durably cached by `DownloadBlobAsync` itself. No new persistence layer is needed.
2. ~~"with `TrustedEndpointValidator` gating" at both retrieve sites~~ — only
   `GroupRosterProfileSyncService.cs:202` validates. `ChatPayloadHandler.cs:388-398` downloads
   unconditionally inside a bare try/catch.
3. ~~`RelayEndpointFallback.Canonical` in the share path~~ — the fallback lives in ingress
   (`HandshakeResponder.cs:270`, `InboundIngressPipeline.cs:367,480`). The actual defect in
   `PersonaNodeFacade.ApproveInboundRequestAsync` is `ShareProfileWithPeerAsync(relayEndpoint: null)`
   → `ProfileSyncWorkflow.cs:305` falls back to `GetDirectByPeerAsync`, which is ambiguous on
   multi-relay topologies and can target a channel keyed to the wrong relay identity.
4. `IPeerProfileQueryService` is already registered for simulator hosts at
   `SimulatedPersonaHost.cs:255` (`AddScoped<IPeerProfileQueryService, PeerProfileQueryService>`);
   the Application root registers the concrete type (`ApplicationServiceCollectionExtensions.cs:62`).

**Remaining gaps:**
1. **No byte-level read path** — `IPeerProfileQueryService.GetProfileAsync` returns
   `PeerProfileReadModel` with `HasAvatar` (bool) only; no `GetAvatarAsync` equivalent.
2. **No Simulator surface** — `ConversationSummaryReadModel`, `PendingInboundRequestReadModel`,
   `ChatMessageReadModel`, and the PersonaInspector tabs carry no peer-avatar field;
   `PngBytesToBitmapConverter` exists and binds `IdenticonPng` (the local identicon, not retrieved
   avatars).
3. **`ChatPayloadHandler` avatar download is ungated** (see correction 2).
4. **`ApproveInboundRequestAsync` relay-endpoint ambiguity** (see correction 3).

## Decisions (locked)

- **AV-1 storage shape**: **Option C — reuse the existing blob cache.** No `AvatarBytes` column on
  `peer_profiles`, no `IPeerAvatarStore`. `PeerProfileRecord.AvatarReference` + `IBlobStorageService`
  + durable `LocalFileChunkStore` already provide persistence; blobs are content-addressed so bytes
  are inherently tied to the `AvatarReference` stored atomically with `Revision` — stale-revision
  overwrite is impossible because the reference IS the address. Inline-only avatars
  (`AvatarReference == null`, `Metadata.AvatarBytes != null`) are already persisted in
  `PeerProfileSnapshotEntity.MetadataBlob` and served via a snapshot fallback in the query service.
- **Endpoint gate**: add `TrustedEndpointValidator` gating to `ChatPayloadHandler`'s avatar download
  (mirroring `GroupRosterProfileSyncService.cs:195-209`), AND re-validate `RelayEndpointUri` at
  query time before any fetch — a stored `BlobReference` is peer-supplied and must never be dialed
  unless `AllowedTrusted`.
- **Surfaces**: conversation roster, inbound-request rows, and transcript senders. Persona rail
  unchanged (a persona's own avatar IS its `IdenticonPng`, already bound).
- **Limits**: avatar PNG hard cap = **512 KiB** (`MaxAvatarBytes`); PNG magic sniff
  (`89 50 4E 47 0D 0A 1A 0A`) in the query service; converter keeps try/catch → null fallback.
- **Avatar buffering**: **no UI state service.** `UiStateService.spec.md` [UISS-001] only
  justifies state services for mutable shared state coordinated across ≥2 ViewModels; avatar
  bytes are immutable content-addressed payloads already funneled through `IPersonaNodeFacade`,
  and no peer-profile-changed event exists to drive reactive invalidation. Instead:
  (a) a **bounded LRU byte cache** on `PersonaNodeFacade` — `PersonaAvatarPngCache`, max **64**
  entries per persona, keyed `peerId`, guarded by `Revision`, caches hits only (no negative
  caching — a transient miss never pins a revision);
  (b) a static `ConditionalWeakTable<byte[], Bitmap>` in `PngBytesToBitmapConverter` — entries
  die with their byte[] keys, so the decode cache is inherently bounded by the LRU above.

## Refinement Status Gate

- [x] Lens 1: Scope & Feature Slice Framing
- [x] Lens 2: Onion Architecture & Primitive Obsession
- [x] Lens 3: Threat Modeling & Security Posture
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design
- [x] Lens 5: Cross-Layer Infrastructure Alignment

Implementation Gate: UNLOCKED (user-approved; merge-to-`main` gate still applies)

(All five lenses evaluated and decisions locked with the user; gate unlocks only on explicit
user approval — same hard gate as the merge-to-`main` rule.)

## Lens Passes (per `architectural-plan-refinement`)

### Scope
- IN: `GetAvatarAsync` query port + impl; `ChatPayloadHandler` avatar-endpoint gate; the
  `ApproveInboundRequestAsync` `relayEndpoint` fix; Simulator read-model fields + facade method +
  AXAML bindings with icon fallback.
- OUT: avatar editing/upload UX beyond the existing identicon flow; Desktop app avatar surfacing;
  new wire formats; new persistence schema of any kind.

### Onion Architecture
- No persistence-layer changes whatsoever (Option C).
- Query side: extend `IPeerProfileQueryService` with
  `Task<byte[]?> GetAvatarAsync(ownerId, peerId, ct)` — thin Application pass-through over
  `IPeerProfileRepository` + `IBlobStorageService` + `IRelayDirectory`; no domain logic in hosts.
- Write side: `ChatPayloadHandler` gains only the validation gate (uses existing
  `ValidatePeerEndpointAsync` + `GetChannelRelayEndpointAsync` helpers).
- Simulator: `IPersonaNodeFacade.GetPeerAvatarAsync` + `AvatarPng` fields on the three read models;
  views bind via existing `PngBytesToBitmapConverter`, falling back to existing emoji icons.

### Threat Modeling
- **Untrusted PNG bytes in UI decode**: cap ≤ 512 KiB at read (`PlaintextSizeBytes`/`ContentLength`
  pre-check + capped stream copy); PNG magic sniff before returning bytes; `Bitmap` decode remains
  inside converter try/catch.
- **Endpoint trust**: `TrustedEndpointValidator` gating at ingest (ChatPayloadHandler) AND at query
  time. The read path is additionally cache-only (`IsCachedLocally` gate — reads never dial the
  network); validation remains as defense-in-depth for the check/fetch race. A `RelayEndpointUri`
  that is not `AllowedTrusted` is never dialed — not even "for cache."
  NOTE: sim relays are `percolator://127.0.0.1:*` (loopback) — validation MUST pass the
  owner-linked `linkedRelays` set because trusted-relay matching is evaluated before the
  private-IP block (`TrustedEndpointValidator.cs:63-68`).
- **Revision monotonicity**: `AvatarReference` is written atomically with `Revision`; blob bytes are
  content-addressed; inline fallback ties by `Metadata.Revision == record.Revision`.
- **SSRF**: stored peer-supplied `RelayEndpointUri` is re-validated at fetch time; a reference that
  is `BlockedSsrf` or `RequiresUserConsent` yields null → icon fallback.
- **Resource bounds**: avatar memory is capped at `64 × ≤512 KiB ≈ 32 MiB` per persona via the LRU;
  the converter's `ConditionalWeakTable` cannot outlive the byte[] keys it decodes.

### Unit Testing
- `ProfileSecurityAndQueryTests`: update ctor; new `GetAvatarAsync` cases (cached blob, inline
  fallback, untrusted URI not fetched, oversized blob, absent profile).
- New `StubBlobStorageService` test double (call counter + settable result) in
  `Percolator.Application.Tests/TestDoubles`.
- `ChatPayloadHandlerTests`: gate regression — trusted avatar URI downloads once; untrusted URI
  does not call `DownloadBlobAsync` and does not fail ingestion. Extend `FakeBlobStorageService`
  with `DownloadCallCount` + settable `DownloadResult`.
- No test-only hooks or synthetic entities in production paths (anti-shortcut-discipline).

### Infrastructure Alignment
- No schema changes; no new DI registrations (`IPeerProfileQueryService` already scoped for sim
  hosts at `SimulatedPersonaHost.cs:255`; `IBlobStorageService`/`IRelayDirectory`/`IPeerProfileRepository`
  already registered via `AddBlobStorageInfrastructure` / `AddAuthenticatedInfrastructure`).

## Implementation Tickets (T-1..T-8 — all complete)

The eight tickets delivered the full peer-avatar pipeline end to end: `IPeerProfileQueryService.GetAvatarAsync` plus `DisplayName`/`AvatarPng`/`Revision` fields on `PeerProfileReadModel` resolve avatar bytes strictly from the local cache — trusted-relay blob via `IBlobStorageService` or revision-matched inline snapshot, never dialing the network from a read path (T-1/T-2). `ChatPayloadHandler` fetches avatar blobs only from trusted linked-relay endpoints during profile ingest and logs fetch failures (T-3). `ApproveInboundRequestAsync` shares the approver's profile capability back to the requester on approval via the learned `PeerMailboxRoutingCapability` route (T-4). `PersonaNodeFacade` populates `AvatarPng`/`DisplayName` across the conversation roster, inbound requests, and transcripts through a per-persona bounded `PersonaAvatarPngCache` (64 entries, revision-guarded, hits-only), fault-isolated so avatar failures degrade to null rather than breaking the read (T-5/T-6). All three AXAML surfaces overlay a peer `Image` — decoded through `PngBytesToBitmapConverter`'s static `ConditionalWeakTable` — over the existing emoji/identicon fallbacks (T-7). Coverage: query-service avatar cases, handler trust-gate tests, and cache MRU/eviction tests (T-8). Bring-up fixes folded in afterward: name-hash identicon seed parity, publish-profile-on-link via canonical `EnsureMailboxProvisionedAsync`, display-name resolution in transcripts and pending requests.

## Verification Gate (before merge)

- `dotnet build source/Percolator.sln` clean.
- `dotnet test` on `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`,
  `Percolator.Simulator.Tests`, `Percolator.Infrastructure.Tests`; `ApplicationIntegrationTests`
  8/8 green.
- Self-review vs. `anti-shortcut-discipline` invariants + QMS Workflow B findings report.
- Manual sim check: 1 exchange + 2 personas, approve inbound request → peer avatar visible in
  conversation roster, inbound-request row, and transcript messages (identicon/emoji otherwise).
- **HARD GATE: stop and ask for explicit approval before merging to `main`.**

## Post-Implementation Audit — Follow-up Tickets

Retrospective audit against `anti-shortcut-discipline` invariants after T-1..T-8 plus the
publish-on-link / canonical-provisioning fixes. Ordered by severity.

### F-1 — Eliminate cross-host RAM peeking in `SimulatedPersonaHost` + three functional fixes (invariants 2/13)

`SimulatedPersonaHost` holds `HomeRelay` (`ISimulatedRelayHost` — a live object reference
into another simulated node) and reads `BoundEndpoint`/`BoundPort`/`RelayIdentityId` off it
at runtime. Values equal the advertised endpoint today (`SimulatedRelayHost.Endpoint`
derives from the same fields), but a real client only knows what it recorded at link time —
if advertised ≠ bound is ever exercised, the sim uses bound internals and hides the failure
a real client would hit.

Three functional defects ride along with the peeking and must be fixed in the same pass:

1. **`DrainMailboxAsync` (~lines 413–455) no-ops for directory-linked personas.** The early
   return `if (… || HomeRelay == null || …) return 0` fires whenever `LinkExchangeAsync`
   was used instead of `AssignHomeRelayAsync` — `LinkExchangeAsync` never sets `HomeRelay`.
   Fix: build drain targets from `IRelayDirectory.ListAsync` entries where
   `EnabledOwnerIdentityIds.Contains(PublicIdentityId)` and await drain convergence across
   **all** such entries (not `FirstOrDefault`) — multi-relay personas must drain every
   linked mailbox.
2. **`PublishProfileAsync` (~lines 360–369) provisions only the first linked relay** while
   `PublishOwnProfileAsync` uploads to **all** linked relays (`foreach (var relay in
   linkedRelays)`). Loop `EnsureMailboxProvisionedAsync` over every linked relay so each
   upload target is provisioned.
3. **`AssignHomeRelayAsync` (~line 565) calls `LinkIdentityAsync(…, MailboxDrainToken, ct)`
   without a registration id**, reintroducing the binding-id divergence on the legacy path.
   Route `AssignHomeRelayAsync` through the canonical link helper (or pass the canonical
   registration id) so both paths converge on one registration identity.

Keep `HomeRelay` strictly as harness wiring (address hand-off at link time is legitimate);
remove all runtime reads of `Bound*` internals.

### F-2 — Delete `IngestGroupBroadcastAsync` (dead transport-bypass surface)

`SimulatedPersonaHost.IngestGroupBroadcastAsync` (~line 502) and its `ISimulatedPersonaHost`
declaration have zero callers. It fabricates a `MailboxEnvelope` in-process (invented
`EnvelopeId`, synthetic 7-day expiry, fallback `127.0.0.1:1` unwrap endpoint) and feeds
unwrap+ingress directly — a synthetic wire object no real client can produce, bypassing
relay mailbox enqueue, drain auth, ordering, and offline buffering (invariant 13). Delete
from impl + interface; group delivery must arrive via real mailbox drain if re-added.

### F-3 — Deterministic awaits in scenario/preset runners (invariant 15)

`SimulatorPresetRunner` has ~14 `Task.Delay(100–800ms)` calls and `ScenarioRunnerService`
~8 more (200–500ms) used as synchronization substitutes for protocol outcomes (delivery,
drain, handshake completion). Replace with `ISimulatorStateBus.Signals` awaits /
deterministic tokens per invariant 15. Phased: preset runner first (fewer sites), then the
scenario action framework.

### F-4 — Unanchored fire-and-forget `Task.Run` refresh fanouts

`SimulatorTopologyStateService` (~lines 98–104, 152–158): every `IsOnline`/`Events` pulse
spawns `Task.Run(async () => await Refresh…)` — exceptions unobserved (invariant 6), tasks
outlive the disposed subscription anchor, and bursty event streams spawn unbounded
concurrent refreshes on the same node. Use a **coalescing 1-item bounded channel
(`BoundedChannelFullMode.DropWrite`) or a gated coalescing loop per node** — not a
`SemaphoreSlim` queue, which would stack N sequential DB refreshes during an event burst.
Observe/log failures.

### F-5 — Surface discarded async results (invariant 6)

- `SimulatorTopologyStateService.SpawnPersonaAsync` (~line 142): `LinkExchangeAsync`
  result discarded — a persona whose link fails still "spawns" (no relay → profile never
  hosted → peer name/avatar silently missing — exactly how the original bug stayed
  invisible). Log + publish a failure signal; consider failing the spawn.
- `SimulatedPersonaHost.StartAsync` (~line 312): `PublishProfileAsync` result discarded.
  Still needed for the legacy `AssignHomeRelayAsync` path; log the failure result.

### F-6 — `ChatInitialPayloadProvider` advertises hardcoded `revision = 1`

`ChatInitialPayloadProvider.cs:73` (shared `Percolator.Apps.Chat` — affects Desktop too):
0-RTT capability always claims revision 1. Benign for first fetch (`minRevision` guard +
hosted revision wins), but a re-handshake can never signal a newer revision — peers rely
solely on `ShareProfileWithPeerAsync` re-shares. Inject `IIdentityProfileRepository` and
advertise `profile?.ProfileRevision ?? 1u`.

### F-7 — Multi-relay endpoint/identity mismatches (DO NOT relax endpoint trust)

**Rejected approach (recorded so it isn't re-proposed):** relaxing the shared-relay check
in `HandleProfileCapabilityAsync` for "cross-relay" peers. Unsafe in Percolator P2P —
unlike Signal's single hardcoded server, peers control `ProfileCapabilityDto.SourceEndpoint`
and `AvatarReference.RelayEndpointUri`. Auto-fetching a profile/avatar or auto-sending UAK
traffic to an unlinked peer-supplied server without consent violates
**SYS-UNTRUSTED-ENDPOINT-CONSENT** and **HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK**: any peer could
embed `percolator://attacker-ip-logger:5100` to silently deanonymize the victim's IP.
Percolator Exchanges are **non-federated by design** — every DirectChannel/GroupChannel
lives on a shared `RelayIdentityId` (`OutboundConnectionWorkflow` enforces
`EXCHANGE_NOT_LINKED`). The shared-relay gate stays.

The real defects are three endpoint-vs-identity matching bugs that make even
*correctly-shared* relays fail the gate:

1. **Wrong relay advertised on multi-relay handshakes** — `ChatInitialPayloadProvider.cs`
   (~lines 87–89): matches `r.Endpoint == directChannel.RelayEndpoint` instead of
   `r.RelayIdentityId == directChannel.RelayIdentityId`, then falls back to
   `relays.FirstOrDefault(…)` — a persona linked to [RelayA, RelayB] initiating on RelayB
   can advertise RelayA as `SourceEndpoint`, causing exactly the UAK/avatar rejection this
   ticket originally mis-attributed to the trust gate. Match by `RelayIdentityId`; drop or
   constrain the arbitrary fallback.
2. **Cross-persona vault leak in `ChatPayloadHandler`** (~lines 216–218):
   `_relayDirectory.ListAsync(ct)` is not filtered by
   `entry.LinkedOwnerIdentityIds.Contains(context.RecipientIdentityId)` when resolving
   `capabilityRelayIdentityId` from the endpoint — Persona 1 will match a relay linked only
   by Persona 2 in the same vault. Filter by `context.RecipientIdentityId` and prefer
   `directChannel?.RelayIdentityId` over endpoint string equality.
3. **Single-channel broadcast limit in `ProfileSyncWorkflow`**:
   `BroadcastProfileToActiveContactsAsync` (~line 366) calls
   `ShareProfileWithPeerAsync(…, relayEndpoint: null)` → `GetDirectByPeerAsync`
   (`FirstOrDefaultAsync`), updating only one arbitrary channel when two peers share
   multiple Exchanges; ~line 317 and ~line 395 resolve relays by `r.Endpoint ==
   directChannel.RelayEndpoint` / `group.RelayEndpoint` instead of `RelayIdentityId`.
   Iterate every direct channel per peer and match by `RelayIdentityId`.

### F-8 — `GetProfilesAsync` N+1 → batch repository method

`PeerProfileQueryService.GetProfilesAsync` loops `GetByPeerIdAsync` per peer — N DB queries
per transcript render. `IPeerProfileRepository` (PluginSdk) has no batch getter. Add
`GetByPeerIdsAsync(owner, ids)` to the port + SQLite impl; rewrite the loop to one query.
Also update **both** `InMemoryPeerProfileRepository` test doubles
(`Percolator.Application.Tests` and `Percolator.Apps.Chat.Tests`) when the port changes.

### F-9 — `UpdateProfile`/`RotateProfileKey` sync-over-async

`SimulatedPersonaHost.RotateProfileKey` (~line 331) calls
`RotateProfileKeyAsync(...).GetAwaiter().GetResult()` because `UpdateProfile` is
synchronous. Works in sim (no sync context) but blocks a thread and is deadlock-prone if
the context ever changes. Make `UpdateProfile` and its callers async end-to-end.

### F-10 — Wire payload inspector: read-only `TextBox` for copyable payload text

`TelemetryDockView.axaml` (~lines 331, 347): `SelectableTextBlock` for `RawDetailsJson` /
`RawPayloadHexPreview` doesn't scroll and offers limited selection. Replace with
`TextBox IsReadOnly="True" AcceptsReturn="True"` + scrollbars for select-all/copy and
scrollable payload inspection.

### F-11 — Minor cleanups

- `ResetEnvironmentAsync` catch-all swallows dispose failures silently (~lines 295, 309) —
  add a warning log.
