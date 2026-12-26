# Simulator Avatar Retrieval — Implementation Plan

**Status**: `⬜ Draft — pending plan refinement + review gate`
**Worktree**: `percolator\sim-avatars` (branch `sim-avatars`, cut from `beff5a46`)
**Owner**: TBD — merged to `main` ONLY with explicit user approval.

## Intent

Surface retrieved peer profile pictures in the Simulator UI. The production pipeline is already
end-to-end; the gap is (a) downloaded avatar bytes are never persisted, (b) no read model exposes
bytes to hosts, and (c) the Simulator has no avatar surface for remote peers.

## Current State (verified on `beff5a46`)

**Pipeline that already works:**
- Publish: `ProfileSyncWorkflow` encrypts avatar PNG via `IBlobCryptoService.EncryptAndPackageAsync`,
  uploads the blind blob, and stores `BlobReference` in `ProfileMetadata` (`avatar_bytes` /
  `avatar_reference` in `profile.proto`). `SimulatedPersonaHost` uploads its identicon as a blind
  avatar blob at revision 1.
- Retrieve: `ChatPayloadHandler` (~line 386-398, 1:1 ProfileCapability) and
  `GroupRosterProfileSyncService` (~line 193-230, group rosters) decrypt `ProfileMetadata`, persist
  `PeerProfileRecord` + `PeerProfileSourceSnapshot`, and call
  `IBlobStorage.DownloadBlobAsync` for `AvatarReference` with `TrustedEndpointValidator` gating.
- Persistence: `PeerProfileSourceSnapshot.Metadata.AvatarBytes` (inline form) round-trips through
  `PeerProfileMetadataStorageSerializer` (proto). `PeerProfileRecord` stores only `AvatarReference`.

**Gaps:**
1. **Blob-downloaded bytes are discarded** — both call sites check `IsFailure` and drop
   `BlobDownloadResult`. Nothing persists the rendered avatar for blob-hosted avatars.
2. **No byte-level read path** — `IPeerProfileQueryService.GetProfileAsync` returns
   `PeerProfileReadModel` with `HasAvatar` (bool) only; no `GetAvatarAsync` equivalent.
3. **No Simulator surface** — `PersonaSummary`, `PersonaRailItemViewModel`, `NodeModels`, and the
   PersonaInspector tabs carry no peer-avatar field; `PngBytesToBitmapConverter` exists and binds
   `IdenticonPng` (the local identicon, not retrieved avatars).
4. **Relay-endpoint isolation violation** (pre-existing, must fix in scope):
   `PersonaNodeFacade.ApproveInboundRequestAsync` (~line 344) calls
   `ShareProfileWithPeerAsync` **without** `relayEndpoint` → falls back to
   `RelayEndpointFallback.Canonical` → capability-share session/registration keyed to the wrong
   endpoint on multi-relay topologies — will fail `TrustedEndpointValidator` avatar checks
   exactly where this feature needs them.

## Lens Passes (per `architectural-plan-refinement`)

### Scope
- IN: persist retrieved avatar bytes (blob + inline); byte-level query port; Simulator persona/
  conversation/inbound-request avatar surfaces with identicon fallback; the `relayEndpoint` fix.
- OUT: avatar editing/upload UX beyond the existing identicon flow; Desktop app avatar surfacing
  (follow the same pattern later if desired); new wire formats.

### Onion Architecture
- `PeerProfileRecord`/snapshot and `IPeerProfileRepository` live in `Percolator.PluginSdk.Profiles`
  (driven port). Decision needed: extend `PeerProfileRecord` with an `AvatarBytes` column (storage
  migration on `SqlitePeerProfileRepository`) **vs.** a separate `IPeerAvatarStore` port keyed
  `(ownerId, peerId)`. Prefer the separate store if the record's schema churn is risky; prefer the
  column if snapshot/record unification is cleaner. **Decide in plan refinement, not mid-code.**
- Query side: extend `IPeerProfileQueryService` with
  `Task<byte[]?> GetAvatarAsync(ownerId, peerId, ct)` (or a `PeerAvatarReadModel`) — a thin
  Application pass-through; no domain logic in the host layer.
- Write sites: persist `BlobDownloadResult` bytes at `ChatPayloadHandler` (~392) and
  `GroupRosterProfileSyncService` (~214) after successful download; also persist inline
  `decrypted.AvatarBytes` when `AvatarReference == null`.
- Simulator: `PersonaNodeFacade`/`SimulatedPersonaHost` expose a `GetPeerAvatarPngAsync` facade
  call; VM models carry `AvatarPng?` bytes; views bind via existing `PngBytesToBitmapConverter`,
  falling back to `IdenticonPng`.

### Threat Modeling
- **Untrusted PNG bytes in UI decode**: cap byte size at persistence AND at bind time; decode in
  try/catch with identicon fallback on failure; verify PNG magic header before constructing
  `Bitmap` (cheap sniff — full decode robustness is Avalonia/Skia's).
- **Endpoint trust**: keep `TrustedEndpointValidator` gating before download — do not widen trust
  for the store path. A `BlobReference.RelayEndpointUri` that fails validation must be dropped,
  not fetched "for cache."
- **Revision monotonicity**: bytes must be tied to the profile `Revision`; a stale fetch must not
  overwrite newer bytes (respect the existing rollback check at `GroupRosterProfileSyncService:158`).
- **Blob size**: enforce a hard cap (suggest ≤ 512 KiB) at `BlobDownloadResult` → store time;
  `EncryptAndPackageAsync` callers already bound plaintext size.

### Unit Testing
- `InMemory*` test doubles for the avatar store; serializer round-trip test for any new
  persistence field (mirror `SqlitePendingHandshakeRepositoryTests` / storage-serializer tests).
- `PeerProfileQueryServiceTests`: `GetAvatarAsync` returns bytes for inline and blob-persisted
  avatars, null when absent.
- Regression: `ChatPayloadHandler` avatar download persists bytes (assert store write) and a
  failed download does not clear prior bytes.
- No test-only hooks or synthetic entities in production paths (anti-shortcut-discipline).

### Infrastructure Alignment
- `Sqlite*` schema change requires migration logic consistent with existing
  `SqliteDatabaseMigrator` patterns; if the separate-store option is chosen, a new table is
  additive and migration-free.
- Simulator hosts resolve via DI scope — the new port registers in
  `InfrastructureServiceCollectionExtensions` + `ApplicationServiceCollectionExtensions`
  (verify the Application root parity gap noted for `IGroupReconcileGate` doesn't repeat).

## Work Items

- [ ] **AV-1**: Plan refinement pass → choose record-column vs. separate-store; get review gate OK.
- [ ] **AV-2**: Persistence port + Sqlite/InMemory impls + storage-serializer round-trip tests.
- [ ] **AV-3**: Write-path: persist bytes at both download sites + inline path; revision-tied.
- [ ] **AV-4**: Query: `GetAvatarAsync` on `IPeerProfileQueryService` + read model + unit tests.
- [ ] **AV-5**: `PersonaNodeFacade.ApproveInboundRequestAsync` — pass requester route `RelayEndpoint`.
- [ ] **AV-6**: Simulator surfaces: `PersonaSummary`/rail item, `PersonaConversationsTab`,
  `PersonaInboundRequestsTab` — `AvatarPng` binding with identicon fallback.
- [ ] **AV-7**: Verify — `Percolator.Application.Tests` (254+), `ApplicationIntegrationTests` (8/8),
  targeted new tests; manual sim check (2 personas, avatar visible).

## Verification Gate (before merge)

- All builds clean; `Percolator.Application.Tests` 254+ green; `ApplicationIntegrationTests` 8/8.
- Self-review vs. `anti-shortcut-discipline` invariants + QMS Workflow B findings report.
- **HARD GATE: stop and ask for explicit approval before merging to `main`.**
