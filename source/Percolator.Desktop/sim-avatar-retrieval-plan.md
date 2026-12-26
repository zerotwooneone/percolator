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

## Post-Implementation Audit — Simulator Architecture & Anti-Bypass Pass (`SIM-ARCH-01..08`)

Retrospective audit against `anti-shortcut-discipline`, strict DDD hexagonal boundaries, and Desktop/Simulator parity after `T-1..T-8`. Rather than patching symptoms inside `Percolator.Simulator`, the follow-ups (`F-1..F-11`) are consolidated into **8 ordered, self-contained mechanical tickets (`SIM-ARCH-01..08`)** that eliminate cached secrets on host objects, unify persona provisioning & protocol workflows with `Percolator.Desktop`, remove cross-host RAM peeking, and enforce hard reflection/IL anti-bypass guardrails in `dotnet test`.

**Traceability from `F-1..F-11`:**
- `F-1` (cross-host `HomeRelay` peeking + multi-relay drain/publish fixes) + `F-2` (`IngestGroupBroadcastAsync` removal) → **`SIM-ARCH-03`**
- `F-3` (deterministic event-driven presets & scenarios + `Task.Delay` ban) → **`SIM-ARCH-07`**
- `F-4` (coalesced per-node reactive refresh) + `F-11` (`ResetEnvironmentAsync` warning log) → **`SIM-ARCH-06`**
- `F-5` (surface discarded link/publish `DomainResult`s + gRPC `ProbeRelayIdentity` on link) + `T-4` promotion → **`SIM-ARCH-02`** & **`SIM-ARCH-03`**
- `F-6` (real `ProfileRevision` in 0-RTT capability) + `F-7` (multi-relay `RelayIdentityId` & multi-persona owner filtering while preserving `SYS-UNTRUSTED-ENDPOINT-CONSENT`) → **`SIM-ARCH-04`**
- `F-8` (batch `IPeerProfileRepository.GetByPeerIdsAsync`) → **`SIM-ARCH-05`**
- `F-9` (`RotateProfileKey` sync-over-async + Desktop missing-`PQSPK` production bug + cached host secrets removal) → **`SIM-ARCH-01`**
- `F-10` (scrollable read-only `TextBox` in `TelemetryDockView`) → **`SIM-ARCH-08`**

**Standing Mechanical Execution Rules (all `SIM-ARCH-*` tickets):**
- Dev-only greenfield DB (vault files are deleted before use; zero legacy schema migration shims or nullable compatibility sentinels).
- Zero primitive obsession: use existing domain value objects (`PublicIdentityId`, `DeviceId`, `IdentityKey`, `DhPublicKey`, `SignedPreKeyId`, `PqPreKeyId`, `RelayEndpoint`, `ChannelId`).
- Zero `IServiceProvider` exposure on Simulator interfaces; zero secret key material (`ISensitiveSecret`) cached in C# fields on host wrappers.
- Every ticket MUST leave `dotnet build source/Percolator.sln --no-restore --nologo -v q` at `0` errors and pass its scoped `Verify` commands before moving to the next ticket.

---

### `SIM-ARCH-01` ⬜ — Shared `IPersonaProvisioningService`, Pre-Key Maintenance Operations & Removal of Cached Host Secrets (`F-9` + Desktop Missing-`PQSPK` Fix)
- **Dependencies**: `T-1..T-8`.
- **Allowed Projects**: `Percolator.Application`, `Percolator.Desktop`, `Percolator.Simulator`, `Percolator.Application.Tests`, `Percolator.Desktop.Tests`, `Percolator.Simulator.Tests`.
- **Root-Cause Diagnosis**:
  1. **Desktop production bug masked by Simulator duplicate setup**: `Percolator.Desktop/Common/Services/PersonaDirectoryService.cs:88-107` (`CreateAsync`) generates `IdentityKey`, `ProfileKey`, and classical `SignedPreKey`, **but omits the Post-Quantum Signed Pre-Key (`PQSPK` via `GeneratePqPreKeyPair` + `StorePqSignedPreKeyAsync`)**, causing `GrpcRelayMailboxProvisioner.PublishPreKeyBundleAsync` to fail with `KEY_MATERIAL_MISSING`. `SimulatedPersonaHost` hand-rolled its own key generation that seeded `PQSPK`, hiding the bug.
  2. **Cached secrets & sync-over-async on `SimulatedPersonaHost` (`F-9`)**: `SimulatedPersonaHost` caches `_identityPrivateKey`, `_signedPreKeyPrivate`, `_pqSignedPreKeyPrivate`, `ProfileKey`, and `MailboxDrainToken` in C# fields on the host object, and `PersonaNodeFacade.RotateSignedPreKeyAsync` / `ReplenishOneTimePreKeysAsync` reach into `_personaHost.IdentityPrivateKey` directly without zeroizing generated private keys, while `UpdateProfile` calls `RotateProfileKeyAsync(...).GetAwaiter().GetResult()`.
- **Mechanical Implementation Steps**:
  1. **Add `IPersonaProvisioningService` in `Percolator.Application`**:
     - Create `source/Percolator.Application/Identities/IPersonaProvisioningService.cs`:
       ```csharp
       namespace Percolator.Application.Identities;

       using System.Threading;
       using System.Threading.Tasks;
       using Percolator.Domain.Common;
       using Percolator.Domain.Identities;
       using Percolator.Domain.Identities.ValueObjects;
       using Percolator.Domain.Security.ValueObjects;

       public sealed record ProvisionedPersonaIdentity(
           PublicIdentityId IdentityId,
           string DisplayName,
           IdentityKey IdentityPublicKey,
           SignedPreKeyId InitialSignedPreKeyId,
           PqPreKeyId InitialPqSignedPreKeyId);

       public interface IPersonaProvisioningService
       {
           Task<DomainResult<ProvisionedPersonaIdentity>> ProvisionUserPersonaAsync(
               PublicIdentityId identityId,
               string displayName,
               DeviceId deviceId,
               CancellationToken ct = default);
       }
       ```
     - Create `source/Percolator.Application/Identities/PersonaProvisioningService.cs`:
       - Inject `(IIdentityProfileRepository profileRepo, ILocalIdentityKeyStore keyStore, IPrivatePreKeyStore preKeyStore, ICryptoEngine cryptoEngine, IDateTimeProvider timeProvider)` (throw `ArgumentNullException` on null).
       - In `ProvisionUserPersonaAsync`:
         1. Validate `!identityId.IsValid` → `Failure(new DomainError("INVALID_IDENTITY_ID", "Identity ID must be valid."))`, `!deviceId.IsValid` → `Failure(new DomainError("INVALID_DEVICE_ID", "Device ID must be valid."))`, and `IdentityProfile.Create(identityId, (displayName ?? string.Empty).Trim(), IdentityRole.UserPersona, _timeProvider)` (propagate failure if invalid).
         2. Generate `(ikPriv, ikPub) = _cryptoEngine.GenerateEphemeralKeyPair()`, `(spkPriv, spkPub) = _cryptoEngine.GenerateEphemeralKeyPair()`, `(pqPriv, pqPub) = _cryptoEngine.GeneratePqPreKeyPair()`, and `using var profileKey = ProfileKey.Generate();`.
         3. Inside `try { ... } finally { ikPriv.Dispose(); spkPriv.Dispose(); pqPriv.Dispose(); }`:
            - `var identityKey = IdentityKey.FromSpan(ikPub.Span);`
            - `await _keyStore.SaveIdentityKeysAsync(identityId, ikPriv, identityKey, profileKey, ct).ConfigureAwait(false);`
            - `var spkSig = DeviceLinkProof.FromSpan(_cryptoEngine.SignEd25519(ikPriv.Span, spkPub.Span));`
            - `var spkId = await _preKeyStore.StoreSignedPreKeyAsync(identityId, deviceId, spkPriv, spkPub, spkSig, ct).ConfigureAwait(false);`
            - `var pqSig = DeviceLinkProof.FromSpan(_cryptoEngine.SignEd25519(ikPriv.Span, pqPub.Span));`
            - `var pqSpkId = await _preKeyStore.StorePqSignedPreKeyAsync(identityId, deviceId, pqPriv, pqPub, pqSig, ct).ConfigureAwait(false);`
            - `await _profileRepo.SaveAsync(profileResult.Value!, ct).ConfigureAwait(false);`
            - Return `DomainResult<ProvisionedPersonaIdentity>.Success(new ProvisionedPersonaIdentity(identityId, profileResult.Value!.DisplayName, identityKey, spkId, pqSpkId))`.
     - Register `services.AddScoped<IPersonaProvisioningService, PersonaProvisioningService>();` in `source/Percolator.Application/DependencyInjection/ApplicationServiceCollectionExtensions.cs` (`AddPercolatorApplication`).
  2. **Wire `IPersonaProvisioningService` into `Percolator.Desktop`**:
     - In `source/Percolator.Desktop/Common/Services/PersonaDirectoryService.cs`:
       - Replace `ILocalIdentityKeyStore`, `IPrivatePreKeyStore`, `ICryptoEngine`, and `IDateTimeProvider` constructor fields (only used in `CreateAsync`; keep `IIdentityProfileRepository _profiles`, `IDesktopSettingsRepository _settings`, `IServiceScopeFactory _scopeFactory`, `IRelayDirectory _relayDirectory`) with `IPersonaProvisioningService _provisioning` (or resolve `IPersonaProvisioningService` from `_scopeFactory.CreateScope()` so `PersonaDirectoryService` has zero captive scoped dependencies!). **Exact choice**: resolve `var provisioning = scope.ServiceProvider.GetRequiredService<IPersonaProvisioningService>();` inside `using var scope = _scopeFactory.CreateScope();` in `CreateAsync`, calling `var res = await provisioning.ProvisionUserPersonaAsync(identityId, trimmed, DeviceId.Primary, ct)` (throwing `InvalidOperationException(res.Error.Description)` on failure), and remove unused `_keys`, `_preKeys`, `_crypto`, `_time` constructor parameters from `PersonaDirectoryService`.
       - Update `source/Percolator.Desktop.Tests/Common/DirectoryServiceTests.cs` to match the simplified `PersonaDirectoryService` constructor and mock `IServiceScopeFactory` returning `IPersonaProvisioningService`.
  3. **Extend `IPreKeyMaintenanceService` for Inspector Read & Explicit Rotation/Replenish**:
     - In `source/Percolator.Application/Delivery/Ports/IPreKeyMaintenanceService.cs`, add:
       ```csharp
       public sealed record PersonaPreKeyStateReadModel(
           IdentityKey IdentityPublicKey,
           DhPublicKey? CurrentSignedPreKeyPublic,
           int CurrentSignedPreKeyId,
           int AvailableOneTimePreKeyCount,
           int AvailablePqOneTimePreKeyCount,
           int CurrentPqSignedPreKeyId);
       ```
       and three methods on `IPreKeyMaintenanceService`:
       - `Task<DomainResult<PersonaPreKeyStateReadModel>> GetLocalPreKeyStateAsync(PublicIdentityId ownerId, DeviceId deviceId, CancellationToken ct = default);`
       - `Task<DomainResult> ForceRotateSignedPreKeyAsync(PublicIdentityId ownerId, DeviceId deviceId, CancellationToken ct = default);`
       - `Task<DomainResult> ReplenishOneTimePreKeysAsync(PublicIdentityId ownerId, DeviceId deviceId, uint count, CancellationToken ct = default);`
     - Implement all three on `PreKeyMaintenanceService` (`source/Percolator.Application/Delivery/PreKeyMaintenanceService.cs`):
       - `GetLocalPreKeyStateAsync`: reads `_identityKeyStore.GetIdentityPublicKeyAsync(ownerId, ct)` (fail `IDENTITY_KEYS_MISSING` if null), `_preKeyStore.GetSignedPreKeyAsync(ownerId, deviceId, ct)`, `_preKeyStore.CountAvailableOneTimePreKeysAsync(ownerId, deviceId, ct)`, `_preKeyStore.CountAvailablePqOneTimePreKeysAsync(ownerId, deviceId, ct)`, and `_preKeyStore.GetPqSignedPreKeyAsync(ownerId, deviceId, cancellationToken: ct)` (dispose `currentPqSpk?.PrivateKey` in `finally`!), returning `PersonaPreKeyStateReadModel`.
       - `ForceRotateSignedPreKeyAsync`: under `_evaluationGate`, loads `using var identityPriv = await _identityKeyStore.GetIdentityPrivateKeyAsync(ownerId, ct)` (fail `IDENTITY_KEYS_MISSING` if null), generates & stores a new X25519 SPK + new ML-KEM-1024 PQSPK (disposing `spkPriv` and `pqPriv` in `finally`), and for each entry in `await _relayDirectory.ListAsync(ct)` where `entry.EnabledOwnerIdentityIds.Contains(ownerId)`, resolves `GetMailboxTokensAsync(ownerId, deviceId, entry.RelayIdentityId, ct)` and calls `_provisioner.PublishPreKeyBundleAsync(ownerId, deviceId, entry.Endpoint, tokens, 0u, 0u, ct)`.
       - `ReplenishOneTimePreKeysAsync`: under `_evaluationGate`, checks `enabledRelays = (await _relayDirectory.ListAsync(ct)).Where(e => e.EnabledOwnerIdentityIds.Contains(ownerId)).ToArray()`. If `enabledRelays.Length > 0`, calls `_provisioner.PublishPreKeyBundleAsync(ownerId, deviceId, relay.Endpoint, tokens, count, count, ct)` for each; otherwise loads `using var identityPriv = await _identityKeyStore.GetIdentityPrivateKeyAsync(ownerId, ct)` (fail `IDENTITY_KEYS_MISSING` if null) and generates/stores `count` EC OPKs + `count` PQOPKs locally, disposing all `OneTimePreKeyMaterial.PrivateKey` and `PqPreKeyMaterial.PrivateKey` instances in `finally`.
     - Add stub implementations on the two other `IPreKeyMaintenanceService` types:
       - `source/Percolator.Application/Delivery/NullPreKeyMaintenanceService.cs`
       - `source/Percolator.Application.Tests/Delivery/MailboxDrainServiceTests.cs` (`RecordingPreKeyMaintenance`, line 446).
  4. **Eliminate Cached Secrets, Duplicate DI & Sync-Over-Async from `SimulatedPersonaHost` & `PersonaNodeFacade`**:
     - In `source/Percolator.Simulator/Features/Topology/ISimulatedPersonaHost.cs` and `SimulatedPersonaHost.cs`:
       - **Delete** `SignedPreKeyPublic`, `SignedPreKeySignature`, `IdentityPrivateKey`, `PqSignedPreKeyId`, `PqSignedPreKeyPublic`, `PqSignedPreKeySignature`, `_identityPrivateKey`, `_signedPreKeyPrivate`, `_pqSignedPreKeyPrivate`, `MailboxDrainToken`, `ProfileKey`, `RotateProfileKey()`, and `UpdateProfile(string, byte[])`.
       - Keep `public IdentityKey IdentityPublicKey { get; private set; } = null!;` (populated in `StartAsync` from `ProvisionUserPersonaAsync`) and add `Task<DomainResult> RerollIdentityProfileAsync(string newDisplayName, byte[] newIdenticonPng, CancellationToken ct = default)` on `ISimulatedPersonaHost` / `SimulatedPersonaHost` which updates `DisplayName` + `IdenticonPng`, rotates `await scope.ServiceProvider.GetRequiredService<ILocalIdentityKeyStore>().RotateProfileKeyAsync(PublicIdentityId, ct)` (`async` — zero `.GetAwaiter().GetResult()`!), and calls `await PublishProfileAsync(advanceRevision: true, ct)`.
       - In `SimulatedPersonaHost.StartAsync`:
         - Delete the ~15 redundant DI re-registrations on lines 225–255 that duplicate `AddAuthenticatedInfrastructure()` (`IChannelLockService`, `IHandshakeReplayFilter`, `IContactRequestCoordinator`, `IRoutingCoordinator`, `IPayloadSender`, `IGroupKeyDistributionService`, `TransportDispatcher`, `ITransportDispatcher`, `RelayDirectoryService`, `IRelayDirectory`), keeping only `IOutboundConnectionWorkflow`, `IInboundConnectionWorkflow`, `IPeerConnectionService`, `IPeerProfileQueryService`, and `ISimulatorChatQueryService` (deleted in `SIM-ARCH-03`).
         - Replace `dbContext.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(ct)` + manual key seeding (lines 259–282) with:
           ```csharp
           await scope.ServiceProvider.GetRequiredService<IDatabaseMigrator>().MigrateAsync(_masterKeyHandle, ct).ConfigureAwait(false);
           var provisioned = await scope.ServiceProvider.GetRequiredService<IPersonaProvisioningService>()
               .ProvisionUserPersonaAsync(PublicIdentityId, DisplayName, DeviceId.Primary, ct).ConfigureAwait(false);
           if (provisioned.IsFailure)
               throw new InvalidOperationException($"Persona provisioning failed: {provisioned.Error.Code} - {provisioned.Error.Description}");
           IdentityPublicKey = provisioned.Value!.IdentityPublicKey;
           ```
         - In `AssignHomeRelayAsync` (removed completely in `SIM-ARCH-03`, kept compiling here): pass `drainToken: null` to `LinkIdentityAsync`.
     - In `source/Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs`:
       - `LinkExchangeAsync`: pass `drainToken: null` to `LinkIdentityAsync` (lets `RelayRegistration.LinkIdentity` mint CSPRNG `DrainToken` + `RegistrationId` canonically in the vault).
       - `CreateInvitationAsync`: delegate to `scope.ServiceProvider.GetRequiredService<IPeerInvitationService>().CreatePeerInvitationAsync(PublicIdentityId, endpoint, ct)` + `IPeerInvitationCodec.Encode(PeerInvitationPayload.FromDomain(invResult.Value!))`.
       - `RerollProfileAsync`: compute `targetName` and `newIdenticon = IdenticonGenerator.CreatePng((uint)targetName.Trim().GetHashCode())`, call `await _personaHost.RerollIdentityProfileAsync(targetName, newIdenticon, ct)`, and emit `PersonaProfileUpdatedEvent`.
       - `GetCryptoStateAsync`, `RotateSignedPreKeyAsync`, `ReplenishOneTimePreKeysAsync`: delegate directly to `IPreKeyMaintenanceService.GetLocalPreKeyStateAsync`, `ForceRotateSignedPreKeyAsync`, and `ReplenishOneTimePreKeysAsync(PublicIdentityId, DeviceId.Primary, 25u, ct)`.
  5. **Tests**:
     - Add `source/Percolator.Application.Tests/Identities/PersonaProvisioningServiceTests.cs`: verify `ProvisionUserPersonaAsync` persists `IdentityProfile`, `IdentityKey`, `ProfileKey`, `SignedPreKey` (valid Ed25519 signature), **and** `PqSignedPreKey` (valid Ed25519 signature over 1,569-byte ML-KEM-1024 public key).
     - Add tests in `source/Percolator.Application.Tests/Delivery/PreKeyMaintenanceServiceTests.cs` for `ForceRotateSignedPreKeyAsync` and `ReplenishOneTimePreKeysAsync`.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Application.Tests --no-restore --filter "FullyQualifiedName~PersonaProvisioning|FullyQualifiedName~PreKeyMaintenance" --verbosity minimal`
  - `dotnet test source/Percolator.Desktop.Tests --no-restore --filter "FullyQualifiedName~DirectoryServiceTests" --verbosity minimal`
  - `dotnet test source/Percolator.Simulator.Tests --no-restore --verbosity minimal`

---

### `SIM-ARCH-02` ⬜ — Shared `IRelayLinkWorkflow`, Automatic `InboundConnectionWorkflow` Profile Share-Back & gRPC PoP Relay Probing (`F-5` + `T-4` Promotion)
- **Dependencies**: `SIM-ARCH-01`.
- **Allowed Projects**: `Percolator.Application`, `Percolator.Simulator`, `Percolator.Application.Tests`, `Percolator.Simulator.Tests`, `Percolator.ApplicationIntegrationTests`.
- **Root-Cause Diagnosis**:
  1. `SimulatorTopologyStateService.SpawnPersonaAsync` (`line 139`), `SimulatorPresetRunner` (`lines 115-116`), and `ScenarioRunnerService` (`line 181`) peek `relay.RelaySigningPublicKey` out of `_exchangeFacades` in memory and pass it into `PersonaNodeFacade.LinkExchangeAsync(endpoint, relaySigningPublicKey)`, bypassing the `IRelayMailboxProvisioner.ProbeRelayIdentityAsync(endpoint)` TLS/gRPC proof-of-possession RPC that real clients execute, and `SpawnPersonaAsync` silently discards the `LinkExchangeAsync` `DomainResult` (`F-5`).
  2. `T-4`'s profile capability share-back on contact approval lives only in `PersonaNodeFacade.ApproveInboundRequestAsync` (`lines 378-399`) instead of `InboundConnectionWorkflow.AcceptRequestAsync`, leaving `Percolator.Desktop` (`DesktopInboundConnectionWorkflow`) without automatic profile share-back on approval.
- **Mechanical Implementation Steps**:
  1. **Add `IRelayLinkWorkflow` in `Percolator.Application`**:
     - Create `source/Percolator.Application/Delivery/IRelayLinkWorkflow.cs` and `RelayLinkWorkflow.cs` (register `services.AddScoped<IRelayLinkWorkflow, RelayLinkWorkflow>();` in `ApplicationServiceCollectionExtensions.AddPercolatorApplication`):
       ```csharp
       public interface IRelayLinkWorkflow
       {
           Task<DomainResult<RelayDirectoryEntry>> LinkAndBootstrapRemoteRelayAsync(
               PublicIdentityId ownerId,
               DeviceId deviceId,
               RelayEndpoint endpoint,
               uint initialOneTimePreKeyCount = 20u,
               CancellationToken ct = default);
       }
       ```
     - Implementation injects `(IRelayDirectory relayDirectory, IRelayMailboxProvisioner provisioner)`:
       1. Check `var existing = (await _relayDirectory.ListAsync(ct)).FirstOrDefault(e => e.Endpoint == endpoint);`.
       2. Obtain `IdentityKey relaySigningKey`: if `existing != null`, use `existing.RelaySigningPublicKey`; otherwise call `var probe = await _provisioner.ProbeRelayIdentityAsync(endpoint, ct)` (if `probe.IsFailure`, return `DomainResult<RelayDirectoryEntry>.Failure(probe.Error)`) and `var reg = await _relayDirectory.RegisterRemoteRelayAsync(endpoint, probe.Value!, ct: ct)` (if `reg.IsFailure`, return failure).
       3. Compute `var relayIdentityId = RelayRegistration.DeriveRelayIdentityId(relaySigningKey);`.
       4. Call `LinkIdentityAsync(relayIdentityId, ownerId, deviceId, ct: ct)` → `EnsureMailboxProvisionedAsync(relayIdentityId, ownerId, deviceId, ct)` → `GetMailboxTokensAsync(ownerId, deviceId, relayIdentityId, ct)` → `_provisioner.PublishPreKeyBundleAsync(ownerId, deviceId, endpoint, tokensResult.Value!, initialOneTimePreKeyCount, initialOneTimePreKeyCount, ct)` (propagating any `DomainResult` failure immediately!).
       5. Return the updated `RelayDirectoryEntry` from `_relayDirectory.ListAsync(ct)` matching `relayIdentityId`.
  2. **Remove `LinkExchangeAsync(endpoint, relaySigningPublicKey)` & `_exchangeFacades` Key Peeking**:
     - On `IPersonaNodeFacade` (`IPersonaNodeFacade.cs:31`) and `PersonaNodeFacade` (`PersonaNodeFacade.cs:201-257`): **delete** the 2-parameter `LinkExchangeAsync(RelayEndpoint endpoint, IdentityKey? relaySigningPublicKey, CancellationToken ct = default)` overload. Keep **only** `Task<DomainResult> LinkExchangeAsync(RelayEndpoint endpoint, CancellationToken ct = default)` calling `IRelayLinkWorkflow.LinkAndBootstrapRemoteRelayAsync(PublicIdentityId, DeviceId.Primary, endpoint, 20u, ct)` followed by `_personaHost.PublishProfileAsync(advanceRevision: false, ct)`.
     - Update all 4 callers to pass only `RelayEndpoint` and check/surface failures (`F-5`):
       - `SimulatorTopologyStateService.SpawnPersonaAsync` (`lines 137-144`): delete `_exchangeFacades` lookup; call `var linkResult = await facade.LinkExchangeAsync(initialRelay, ct).ConfigureAwait(false);` and if `linkResult.IsFailure`, dispose `host`, remove `_personaHosts[nodeId]` / `_personaFacades[nodeId]`, and throw `InvalidOperationException($"Failed to link persona '{displayName}' to exchange {initialRelay}: {linkResult.Error.Code} - {linkResult.Error.Description}")`.
       - `SimulatorPresetRunner.cs:115-116`: call `alice.LinkExchangeAsync(relayBeta.Endpoint, ct)` and `bob.LinkExchangeAsync(relayAlpha.Endpoint, ct)`, throwing `InvalidOperationException` if `!IsSuccess`.
       - `ScenarioRunnerService.cs:181`: call `persona.LinkExchangeAsync(relay.Endpoint, ct)`.
  3. **Promote Profile Share-Back (`T-4`) Into `InboundConnectionWorkflow.AcceptRequestAsync`**:
     - In `source/Percolator.Application/Connections/InboundConnectionWorkflow.cs`:
       - Inject `IInitialHandshakePayloadProvider initialPayloadProvider`, `IPayloadSender payloadSender`, and `ILocalDeviceContext localDeviceContext` into constructor (throw `ArgumentNullException` on null).
       - At the end of `AcceptRequestAsync` (right after `channel.ClearDomainEvents();` at line 160, before `return DomainResult<bool>.Success(true);`), build and send the approver's capability over the newly activated channel:
         ```csharp
         try
         {
             var initialPayload = await _initialPayloadProvider.CreateInitialPayloadAsync(personaId, channel.Id, ct).ConfigureAwait(false);
             if (initialPayload.HasValue)
             {
                 var sendRes = await _payloadSender.SendPayloadAsync(
                     new Percolator.PluginSdk.OutboundPayloadContext(
                         channel.Id,
                         personaId,
                         requesterId,
                         _localDeviceContext.LocalDeviceId,
                         initialPayload.Value.AppId,
                         initialPayload.Value.Payload,
                         Percolator.PluginSdk.DeliveryRoute.RelayedOneToOne),
                     ct).ConfigureAwait(false);
                 if (sendRes.IsFailure)
                 {
                     _logger.LogWarning(
                         "Initial profile capability share-back after accepting {RequesterId} failed: {Code} - {Description}",
                         requesterId, sendRes.Error.Code, sendRes.Error.Description);
                 }
             }
         }
         catch (Exception ex) when (ex is not OperationCanceledException)
         {
             _logger.LogWarning(ex, "Non-fatal error sharing profile capability after accepting {RequesterId}.", requesterId);
         }
         ```
       - In `PersonaNodeFacade.ApproveInboundRequestAsync` (`lines 367-401`): delete the manual `IPeerMailboxRoutingRepository` + `IProfileSyncWorkflow.ShareProfileWithPeerAsync` try/catch block — `ApproveInboundRequestAsync` is now a 4-line delegation to `IInboundConnectionWorkflow.AcceptRequestAsync`.
       - Update `source/Percolator.Application.Tests/Connections/InboundConnectionWorkflowTests.cs` (`lines 75-100`) to pass stub `IInitialHandshakePayloadProvider`, `IPayloadSender`, and `ILocalDeviceContext` (and add 3 null-guard assertions + 1 test asserting `AcceptRequestAsync` dispatches the `IInitialHandshakePayloadProvider` payload via `IPayloadSender` to `requesterId`).
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Application.Tests --no-restore --filter "FullyQualifiedName~InboundConnectionWorkflow|FullyQualifiedName~RelayLinkWorkflow" --verbosity minimal`
  - `dotnet test source/Percolator.ApplicationIntegrationTests --no-restore --verbosity minimal`

---

### `SIM-ARCH-03` ⬜ — Host Encapsulation, Cross-Host De-Seaming, CQRS Query Consolidation & IL Anti-Bypass Guardrails (`F-1` + `F-2` + `SimulatorArchitectureBoundaryTests`)
- **Dependencies**: `SIM-ARCH-02`.
- **Allowed Projects**: `Percolator.Infrastructure`, `Percolator.Simulator`, `Percolator.Simulator.Tests`.
- **Root-Cause Diagnosis**:
  1. `ISimulatedPersonaHost` exposes `IServiceProvider Services`, `ISimulatedRelayHost? HomeRelay`, `GetPrimaryLinkedRelay()`, `AssignHomeRelayAsync(ISimulatedRelayHost)`, and dead transport-bypass `IngestGroupBroadcastAsync` (`F-1`, `F-2`). `DrainMailboxAsync` early-returns `0` whenever `HomeRelay == null` (all `LinkExchangeAsync` personas!) and `PublishProfileAsync` only provisions the first linked relay.
  2. `ISimulatedRelayHost` exposes `IServiceProvider Services` and raw `IRelayMailboxCapabilityStore MailboxStore`.
  3. `SimulatedPersonaHost` registers dead `SimulatorRatchetQueryService` (0 callers) and duplicate `SimulatorChatQueryService` (raw `PercolatorDbContext`), even though `AddChatInfrastructure()` already registers `IChatMessageQueryService`, `IConversationListQueryService`, `IGroupMemberQueryService`, and `IGroupInvitationQueryService`.
  4. No automated architecture test prevents future AI edits from reintroducing cross-host references, `IServiceProvider` backdoors, or direct `PercolatorDbContext` / `IInboundIngressPipeline` calls in Simulator.
- **Mechanical Implementation Steps**:
  1. **Remove Cross-Host References, Transport Bypass & `IServiceProvider` from `ISimulatedPersonaHost` and `ISimulatedRelayHost`**:
     - In `ISimulatedPersonaHost.cs` and `SimulatedPersonaHost.cs`:
       - **Delete** `IServiceProvider Services { get; }`, `ISimulatedRelayHost? HomeRelay { get; }`, `GetPrimaryLinkedRelay()`, `AssignHomeRelayAsync(ISimulatedRelayHost, CancellationToken)`, and `IngestGroupBroadcastAsync(byte[], CancellationToken)` (`F-1`, `F-2`).
       - Replace `Services` with two Driving-Port-gated methods on `ISimulatedPersonaHost`:
         - `void RegisterEventSubscriptions(Action<IEventSubscriber> configure);`
         - `Task<TResult> ExecuteScopedAsync<TResult>(Func<ISimulatorScopedPorts, Task<TResult>> action);` where `internal interface ISimulatorScopedPorts` exposes **only** `T Resolve<T>() where T : class;` backed by a static `ValidateDrivingOrQueryPort(Type t)` guard in `SimulatedPersonaHost`:
           - Throws `InvalidOperationException($"Type '{t.FullName}' is forbidden outside host internals.")` if `t == typeof(IServiceProvider)` || `t == typeof(IServiceScopeFactory)` || `t == typeof(IInboundIngressPipeline)` || `t == typeof(ISealedEnvelopeUnwrapper)` || `t.Namespace?.StartsWith("Percolator.Infrastructure", StringComparison.Ordinal) == true`!
       - Fix `SimulatedPersonaHost.DrainMailboxAsync` (`F-1` fix #1): remove `HomeRelay == null` check; query `var entries = await relayDirectory.ListAsync(ct)` and filter `var activeRelays = entries.Where(e => e.EnabledOwnerIdentityIds.Contains(PublicIdentityId)).ToArray()` (return `0` if `activeRelays.Length == 0`); build `targets = activeRelays.Select(e => new MailboxDrainTarget(PublicIdentityId, e.RelayIdentityId, e.Endpoint)).ToArray()` and await 200ms continuous stability where **every** `target` has `scheduler.HasEstablishedSession(target)` and `(await store.ListByTargetAsync(PublicIdentityId, target.RelayIdentityId, localDeviceId, ct)).Count == 0`. In `SetListeningAsync(true)`, always call `await DrainMailboxAsync(ct)` (remove `if (HomeRelay != null)`).
       - Fix `SimulatedPersonaHost.PublishProfileAsync` (`F-1` fix #2) and `StartAsync` (`F-5`): in `PublishProfileAsync`, filter `var linkedRelays = relayEntries.Where(e => e.LinkedOwnerIdentityIds.Contains(PublicIdentityId)).ToArray()` (return `NO_RELAY` if empty) and loop `EnsureMailboxProvisionedAsync` across **every** `relay` in `linkedRelays` before calling `PublishOwnProfileAsync`. In `StartAsync`, capture `var pubRes = await PublishProfileAsync(advanceRevision: false, ct)` and log a `LogLevel.Warning` entry to `_logSink` if `pubRes.IsFailure && pubRes.Error.Code != "NO_RELAY"`.
     - In `ISimulatedRelayHost.cs`, `SimulatedRelayHost.cs`, and `ExchangeNodeFacade.cs`:
       - **Delete** `IServiceProvider Services { get; }` and `IRelayMailboxCapabilityStore MailboxStore { get; }` from `ISimulatedRelayHost` and `SimulatedRelayHost`.
       - Add `Task PurgeMailboxAsync(RelayDeviceAccountId account, CancellationToken ct = default);` to `ISimulatedRelayHost` / `SimulatedRelayHost` (delegating internally to `_chaosCapabilityStore.PurgeMailboxAsync(account, ct)`) and call `_relayHost.PurgeMailboxAsync(account, ct)` in `ExchangeNodeFacade.PurgeExpiredEnvelopesAsync`.
  2. **Delete `SimulatorRatchetQueryService` & `SimulatorChatQueryService` and Route `PersonaNodeFacade` Through Production Query Services**:
     - Delete 4 files:
       - `source/Percolator.Simulator/Features/Topology/ISimulatorRatchetQueryService.cs`
       - `source/Percolator.Simulator/Features/Topology/SimulatorRatchetQueryService.cs`
       - `source/Percolator.Simulator/Features/DirectChat/ISimulatorChatQueryService.cs`
       - `source/Percolator.Simulator/Features/DirectChat/SimulatorChatQueryService.cs`
     - Register `services.AddSingleton<IPeerContactQueryService, Percolator.Infrastructure.Persistence.Queries.SqlPeerContactQueryService>();` in `InfrastructureServiceCollectionExtensions.AddVaultPersistenceInfrastructure()` (if not already present — `Percolator.Desktop` registers it in `DesktopSessionServiceCollectionExtensions.cs:90`; registering `TryAddSingleton` in `AddVaultPersistenceInfrastructure` makes it available to both Desktop and Simulator).
     - Update `PersonaNodeFacade.cs` to use `_personaHost.RegisterEventSubscriptions(...)` and `_personaHost.ExecuteScopedAsync(...)`, replacing:
       - `ISimulatorChatQueryService.GetTranscriptAsync` in `GetTranscriptAsync` and `MarkConversationReadAsync` with `IChatMessageQueryService.GetMessagesAsync(channelId, beforeTimestampMs: null, limit: 500, currentTimestampMs: (ulong)timeProvider.UtcNow.ToUnixTimeMilliseconds(), ct)` (note: `GetMessagesAsync` returns newest-first or check `SqlChatMessageQueryService` ordering and `.OrderBy(m => m.TimestampUnixMs)` when mapping to Simulator's chronological `ChatMessageReadModel`, mapping `m.Reactions.ToDictionary(r => r.Emoji, r => r.Count)` and `m.Id.Value`!).
       - `GetConversationsAsync`: `IConversationListQueryService` is always registered by `AddChatInfrastructure()` — resolve `ports.Resolve<IConversationListQueryService>()` directly and delete the dead `channelRepo.GetAllGroupsForOwnerAsync` fallback branch!
  3. **Add `source/Percolator.Simulator.Tests/Architecture/SimulatorArchitectureBoundaryTests.cs`**:
     - Implement 4 NUnit `[Test]` methods inspecting `typeof(Percolator.Simulator.App).Assembly` via reflection + IL scanning (reuse the `GetCalledMethods` IL reader pattern from `Percolator.Infrastructure.Tests/Composition/ArchitectureBoundaryTests.cs`):
       1. `PersonaAndRelayTypes_NeverHoldCrossHostReferences`: no type whose name or namespace contains `Persona` has any field, property, constructor parameter, or method signature referencing `ISimulatedRelayHost`, `SimulatedRelayHost`, `IExchangeNodeFacade`, or `ExchangeNodeFacade` (and vice versa for `Relay` / `Exchange` types referencing `ISimulatedPersonaHost` / `SimulatedPersonaHost` / `IPersonaNodeFacade` / `PersonaNodeFacade`).
       2. `SimulatorInterfaces_NeverExposeServiceProviderOrScopeFactory`: no interface declared in `Percolator.Simulator` has a property or method returning `IServiceProvider` or `IServiceScopeFactory`.
       3. `PercolatorDbContext_IsRestrictedToRelayInspectorAndHostBootstrap`: the only types in `Percolator.Simulator` with fields, constructor parameters, or IL method calls referencing `PercolatorDbContext` are `SimulatedRelayHost`, `SimulatorRelayDbContextFactory`, `SimulatorRelayQueryService`, and `SimulatorNotifyingRelayCapabilityStoreDecorator`.
       4. `SimulatorTypes_NeverCallTransportOrIngressBypassSeams`: zero types in `Percolator.Simulator` call any method on `IInboundIngressPipeline`, `ISealedEnvelopeUnwrapper`, or any `Rehydrate` method on Domain/Application aggregates.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Simulator.Tests --no-restore --verbosity minimal`

---

### `SIM-ARCH-04` ⬜ — Multi-Relay & Multi-Persona Profile Capability Fixes (`F-6` + Corrected `F-7`, Preserving `SYS-UNTRUSTED-ENDPOINT-CONSENT`)
- **Dependencies**: `SIM-ARCH-03`.
- **Allowed Projects**: `Percolator.Domain`, `Percolator.Apps.Chat`, `Percolator.Infrastructure`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Infrastructure.Tests`, `Percolator.ApplicationIntegrationTests`.
- **Security Constraint (DO NOT VIOLATE)**:
  - Never relax the shared-relay check in `ChatPayloadHandler` or `TrustedEndpointValidator` to auto-fetch or auto-route UAK traffic to unlinked peer-supplied endpoints (`SYS-UNTRUSTED-ENDPOINT-CONSENT` / `HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK`). Fix the three endpoint-vs-`RelayIdentityId` and multi-persona bugs below instead.
- **Mechanical Implementation Steps**:
  1. **Advertise Real `ProfileRevision` & Match `DirectChannel.RelayIdentityId` in `ChatInitialPayloadProvider`** (`source/Percolator.Apps.Chat/Features/Profiles/ChatInitialPayloadProvider.cs`):
     - Add `IIdentityProfileRepository identityProfileRepository` to `ChatInitialPayloadProvider`'s constructor (`_identityProfileRepository = identityProfileRepository ?? throw new ArgumentNullException(...)`; already registered in DI via `AddVaultPersistenceInfrastructure`).
     - Replace `const uint revision = 1;` (`line 73`) with:
       `var identityProfile = await _identityProfileRepository.GetByIdAsync(localIdentityId, ct).ConfigureAwait(false); uint revision = identityProfile?.ProfileRevision ?? 1u;` (`F-6`).
     - Replace the relay-selection block (`lines 82-90`) with owner-filtered `RelayIdentityId`-first resolution:
       ```csharp
       var directChannel = await _channelRepository.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
       var ownerRelays = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
           .Where(r => r.LinkedOwnerIdentityIds.Contains(localIdentityId))
           .ToArray();
       RelayDirectoryEntry? linkedRelay = null;
       if (directChannel?.RelayIdentityId is { } channelRelayId)
       {
           linkedRelay = ownerRelays.FirstOrDefault(r => r.RelayIdentityId == channelRelayId);
       }
       if (linkedRelay == null && directChannel?.RelayEndpoint != null)
       {
           linkedRelay = ownerRelays.FirstOrDefault(r => r.Endpoint == directChannel.RelayEndpoint);
       }
       if (linkedRelay == null && directChannel == null && ownerRelays.Length == 1)
       {
           linkedRelay = ownerRelays[0];
       }
       ```
       *(Never fall back to `ownerRelays[0]` when a multi-relay persona has `ownerRelays.Length > 1`!)*
  2. **Eliminate Cross-Persona Vault Leak & Prefer `DirectChannel.RelayIdentityId` in `ChatPayloadHandler`** (`source/Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs`, `lines 207-305`):
     - Load `ownerLinkedRelays = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false)).Where(e => e.LinkedOwnerIdentityIds.Contains(context.RecipientIdentityId)).ToArray();` once in `HandleProfileCapabilityAsync`.
     - At `line 216` (`matchesScoped` check): match against `ownerLinkedRelays` (`Host`/`Port` case-insensitive comparison), never unfiltered `ListAsync`.
     - At `lines 256-300`: load `directChannel = await _channelRepo.GetDirectByIdAsync(targetChannelId, ct)` first; resolve `capabilityRelayIdentityId` from:
       1. `directChannel?.RelayIdentityId` if `directChannel?.RelayIdentityId is { } chRelayId && ownerLinkedRelays.Any(r => r.RelayIdentityId == chRelayId)`, else
       2. `ownerLinkedRelays.FirstOrDefault(entry => string.Equals(entry.Endpoint.Host, relayEndpoint.Host, StringComparison.OrdinalIgnoreCase) && entry.Endpoint.Port == relayEndpoint.Port)?.RelayIdentityId`.
       Use that same `capabilityRelayIdentityId` when calling `directChannel.Activate(_timeProvider, relayEndpoint, capabilityRelayIdentityId)`.
  3. **Broadcast Profile Updates Across All Shared Exchanges Per Contact in `ProfileSyncWorkflow`**:
     - Add `Task<IReadOnlyList<DirectChannel>> GetDirectChannelsByPeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken cancellationToken = default);` to `source/Percolator.Domain/Channels/Ports/IChannelRepository.cs`.
     - Implement `GetDirectChannelsByPeerAsync` in `SqliteChannelRepository.cs` (`WHERE c.Type == 0 && c.OwnerIdentityId == ownerGuid && c.RemotePeerId == remoteGuid`) and in the 6 test doubles:
       - `Percolator.Application.Tests/TestDoubles/InMemoryChannelRepository.cs`
       - `Percolator.Apps.Chat.Tests/TestDoubles/InMemoryChannelRepository.cs`
       - `Percolator.Application.Tests/Services/BlobStorageServiceTests.cs` (`FakeChannelRepository`)
       - `Percolator.Application.Tests/Services/PeerConnectionServiceTests.cs` (`FakeChannelRepository`)
       - `Percolator.Infrastructure.Tests/Plugins/BlobStorage/RelayBlobClientTests.cs` (`StubChannelRepository`)
       - `Percolator.Infrastructure.Tests/Transport/Dispatching/TransportDispatcherTests.cs` (`StubChannelRepo`)
     - In `source/Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs`:
       - Filter `_relayDirectory.ListAsync(ct)` by `r.LinkedOwnerIdentityIds.Contains(ownerId)` in `ShareProfileWithPeerAsync` and `BroadcastProfileToActiveContactsAsync`.
       - Match `directChannel` and `group` relays by `r.RelayIdentityId == directChannel.RelayIdentityId` (falling back to `r.Endpoint == directChannel.RelayEndpoint` only when `RelayIdentityId` is null).
       - In `BroadcastProfileToActiveContactsAsync`: for each active non-blocked contact, load `var channels = await _channelRepository.GetDirectChannelsByPeerAsync(ownerId, contact.RemotePeerId, ct)` and share the capability on **every** active `DirectChannel` (`channel.Status == DirectChannelStatus.Active && channel.RelayEndpoint != null`).
  4. **Tests**:
     - `ChatPayloadHandlerTests`: verify Persona B's linked relay in `IRelayDirectory` is **not** matched when `context.RecipientIdentityId` is Persona A (zero cross-persona capability persistence).
     - `ProfileSyncWorkflowTests`: verify `ChatInitialPayloadProvider` advertises `IdentityProfile.ProfileRevision` (`> 1`) and selects the `DirectChannel`'s `RelayIdentityId` on a 2-relay persona; verify `BroadcastProfileToActiveContactsAsync` sends `ProfileCapability` across **both** active `DirectChannel`s when two contacts share two Exchanges.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Apps.Chat.Tests --no-restore --verbosity minimal`
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~ChannelRepository" --verbosity minimal`
  - `dotnet test source/Percolator.ApplicationIntegrationTests --no-restore --verbosity minimal`

---

### `SIM-ARCH-05` ⬜ — Batch `IPeerProfileRepository.GetByPeerIdsAsync` (`F-8`)
- **Dependencies**: `SIM-ARCH-01`.
- **Allowed Projects**: `Percolator.PluginSdk`, `Percolator.Application`, `Percolator.Infrastructure`, `Percolator.Application.Tests`, `Percolator.Apps.Chat.Tests`, `Percolator.Infrastructure.Tests`.
- **Mechanical Implementation Steps**:
  1. Add to `IPeerProfileRepository` (`source/Percolator.PluginSdk/Profiles/IProfilePorts.cs`):
     ```csharp
     Task<IReadOnlyDictionary<PublicIdentityId, PeerProfileRecord>> GetByPeerIdsAsync(
         PublicIdentityId ownerIdentityId,
         IReadOnlyCollection<PublicIdentityId> peerIds,
         CancellationToken ct = default);
     ```
  2. Implement in `source/Percolator.Infrastructure/Persistence/Repositories/SqlitePeerProfileRepository.cs`:
     - Return empty dictionary immediately when `peerIds.Count == 0`; otherwise materialize `var peerGuids = peerIds.Select(id => id.Value).Distinct().ToList();` and execute a single `db.PeerProfiles.AsNoTracking().Where(p => p.OwnerIdentityId == ownerGuid && peerGuids.Contains(p.PeerId)).ToListAsync(ct)` query, mapping each `PeerProfileEntity` to `PeerProfileRecord` keyed by `new PublicIdentityId(entity.PeerId)`.
  3. Implement `GetByPeerIdsAsync` on **both** in-memory test doubles:
     - `source/Percolator.Application.Tests/TestDoubles/InMemoryPeerProfileRepository.cs`
     - `source/Percolator.Apps.Chat.Tests/TestDoubles/InMemoryPeerProfileRepository.cs`
  4. Rewrite `PeerProfileQueryService.GetProfilesAsync` (`source/Percolator.Application/Profiles/PeerProfileQueryService.cs:50-63`) to materialize `var distinctIds = peerIds.Distinct().ToArray();`, call `var records = await _repository.GetByPeerIdsAsync(ownerIdentityId, distinctIds, ct).ConfigureAwait(false);`, and project each entry to `PeerProfileReadModel` in memory (`1` DB query instead of `N`).
  5. Add round-trip batch + owner-isolation test in `SqlitePeerProfileRepositoryTests` and `ProfileSecurityAndQueryTests`.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Application.Tests --no-restore --filter "FullyQualifiedName~ProfileSecurityAndQueryTests" --verbosity minimal`
  - `dotnet test source/Percolator.Infrastructure.Tests --no-restore --filter "FullyQualifiedName~SqlitePeerProfileRepositoryTests" --verbosity minimal`

---

### `SIM-ARCH-06` ⬜ — Coalesced Per-Node Reactive Summary Refresh & Teardown Warning Logs (`F-4` + `F-11`)
- **Dependencies**: `SIM-ARCH-03`.
- **Allowed Projects**: `Percolator.Simulator`, `Percolator.Simulator.Tests`.
- **Mechanical Implementation Steps**:
  1. In `source/Percolator.Simulator/Features/State/SimulatorTopologyStateService.cs`:
     - Add optional `ISimulatorLogSink? logSink = null` parameter to `SimulatorTopologyStateService` constructor (`private readonly ISimulatorLogSink? _logSink;`); pass `sp.GetRequiredService<ISimulatorLogSink>()` in `App.axaml.cs` and `ScenarioCliRunner.cs`.
     - Add a private `CoalescingNodeRefreshLoop : IDisposable` nested class inside `SimulatorTopologyStateService`:
       - Holds `Channel<bool> _signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });`, `CancellationTokenSource _cts = new();`, and a background reader loop `RunAsync(Func<CancellationToken, Task> refresh, Action<Exception> onError)` that awaits `_signal.Reader.WaitToReadAsync(_cts.Token)`, drains `while (_signal.Reader.TryRead(out _)) { }`, invokes `await refresh(_cts.Token).ConfigureAwait(false)`, logs non-cancellation exceptions via `onError`, and exits cleanly on `OperationCanceledException`.
       - `RequestRefresh()` calls `_signal.Writer.TryWrite(true);`.
       - `Dispose()` cancels `_cts`, completes `_signal.Writer`, and disposes `_cts`.
     - In `SpawnExchangeAsync` (`lines 97-107`) and `SpawnPersonaAsync` (`lines 150-160`): instantiate one `CoalescingNodeRefreshLoop` per node, add it to `composite` (`_nodeSubscriptions[nodeId]`), and have both `IsOnline`/`IsListening` and `facade.Events` call `refreshLoop.RequestRefresh()` instead of `Task.Run(...)`. Thread `CancellationToken ct` into `RefreshExchangeSummaryAsync(nodeId, ct)` and `RefreshPersonaSummaryAsync(nodeId, ct)`.
     - In `ResetEnvironmentAsync` (`lines 294-313`, `F-11`): replace both empty `catch { }` blocks around `persona.DisposeAsync()` and `relay.DisposeAsync()` with `catch (Exception ex) { _logSink?.Log(new SimulatorLogEntry(DateTimeOffset.UtcNow, LogLevel.Warning, persona.DisplayName, persona.Id, "TopologyReset", $"Error disposing node during reset: {ex.Message}")); }`.
  2. Add unit test `CoalescingRefresh_BurstOfSignals_CollapsesToAtMostTwoExecutionsAndCancelsOnRemove` in `Percolator.Simulator.Tests`.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Simulator.Tests --no-restore --verbosity minimal`

---

### `SIM-ARCH-07` ⬜ — Event-Driven Deterministic Presets & Scenarios, `Task.Delay` IL Ban & CI Replay Smoke Suite (`F-3`)
- **Dependencies**: `SIM-ARCH-03`, `SIM-ARCH-04`, `SIM-ARCH-06`.
- **Allowed Projects**: `Percolator.Simulator`, `Percolator.Simulator.Tests`.
- **Mechanical Implementation Steps**:
  1. **Create `source/Percolator.Simulator/Features/Scenarios/NodeConvergenceWaiter.cs`**:
     - `internal static class NodeConvergenceWaiter` with zero `Task.Delay` calls — uses R3 `Observable` subscriptions + `TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)` + linked `CancellationTokenSource(timeout)`:
       - `public static async Task WaitUntilPersonaAsync(IPersonaNodeFacade persona, Func<CancellationToken, Task<bool>> condition, TimeSpan timeout, string description, CancellationToken ct = default)`:
         1. Subscribe to `persona.Events` signalling a `Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite })` wake channel **before** the initial check (prevents missed-event races!).
         2. Evaluate `if (await condition(linkedCts.Token).ConfigureAwait(false)) return;`.
         3. Loop `await wake.Reader.WaitToReadAsync(linkedCts.Token)` → drain `TryRead` → re-evaluate `condition`; on timeout throw `TimeoutException($"Timed out after {timeout.TotalSeconds:F1}s waiting for persona '{persona.DisplayName}': {description}")`.
       - `public static async Task WaitUntilExchangeAsync(IExchangeNodeFacade exchange, Func<CancellationToken, Task<bool>> condition, TimeSpan timeout, string description, CancellationToken ct = default)` (identical pattern over `exchange.Events`).
  2. **Eliminate All `Task.Delay` Synchronization from `SimulatorPresetRunner.cs` (13 sites) & `ScenarioRunnerService.cs` (28 sites)**:
     - In `source/Percolator.Simulator/Features/Scenarios/Presets/SimulatorPresetRunner.cs`:
       - Rewrite `WaitAndApproveInboundRequestAsync` to call `NodeConvergenceWaiter.WaitUntilPersonaAsync(approver, async c => (await approver.GetPendingInboundRequestsAsync(c)).Any(r => r.RequesterId == senderId), TimeSpan.FromSeconds(10), "inbound request arrival", ct)` followed by `await approver.ApproveInboundRequestAsync(senderId, ct)` and `WaitUntilPersonaAsync` on the requester for active conversation establishment.
       - Replace every remaining `Task.Delay(...)` with concrete condition awaits: transcript message count/content arrival on recipient (`RunSymmetric1To1Async`, `RunGroupV2EpochRotationAsync`), `exchange.GetMailboxQueuesAsync` held envelope count `>= 3` while Bob is offline and `== 0` + Bob transcript count `>= 3` after `bob.SetDrainActiveAsync(true)` (`RunOfflineBufferingAndRecoveryAsync`), `persona.GetPendingGroupInvitesAsync` arrival before `AcceptGroupInviteAsync`, and `bob.GetGroupEpochAsync(groupId) == 2` after Charlie's eviction.
     - In `source/Percolator.Simulator/Features/Scenarios/ScenarioRunnerService.cs`:
       - Replace all 28 post-step `await Task.Delay(..., ct)` synchronization sleeps with `NodeConvergenceWaiter` condition awaits matching each step's observable outcome (`ForceReDrainAsync` + event-driven state convergence on recipient transcript, pending requests, group invites/epoch, relay queue count, or file transfer session state).
  3. **Enforce `Task.Delay` Ban in `SimulatorArchitectureBoundaryTests.cs`**:
     - Add `[Test] PresetAndScenarioRunners_NeverCallTaskDelay()`: scan IL of `SimulatorPresetRunner`, `ScenarioRunnerService`, and `NodeConvergenceWaiter` (including compiler-generated async state machine nested types `GetNestedTypes(BindingFlags.NonPublic)`) and assert zero calls to `System.Threading.Tasks.Task.Delay`.
  4. **Add Headless Scenario JSON Smoke Test (`#if WINDOWS`)**:
     - Add `source/Percolator.Simulator.Tests/Scenarios/ScenarioReplaySmokeTests.cs` (`#if WINDOWS`, since `SimulatedPersonaHost`/`SimulatedRelayHost` require Windows SChannel TLS on Windows) with `[TestCase("02-relayed-stealth-and-chat.json")]` and `[TestCase("06-group-chat-and-epochs.json")]` running `ScenarioRunnerService.RunScenarioAsync` end-to-end so the Simulator JSON DSL is continuously verified in CI.
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Simulator.Tests --no-restore --verbosity minimal`

---

### `SIM-ARCH-08` ⬜ — Wire Payload Inspector Scrollable Read-Only `TextBox` (`F-10`)
- **Dependencies**: none (independent XAML polish).
- **Allowed Projects**: `Percolator.Simulator`.
- **Mechanical Implementation Steps**:
  1. In `source/Percolator.Simulator/Features/TelemetryDock/TelemetryDockView.axaml` (`lines 328-353`), replace both `<SelectableTextBlock ... />` elements inside the two `<Border>` blocks with scrollable read-only `<TextBox>` controls:
     ```xml
     <TextBox Text="{Binding RawDetailsJson, Mode=OneWay, FallbackValue='(No payload details captured)'}"
              IsReadOnly="True"
              AcceptsReturn="True"
              TextWrapping="Wrap"
              MaxHeight="220"
              ScrollViewer.VerticalScrollBarVisibility="Auto"
              Background="Transparent"
              BorderThickness="0"
              Padding="0"
              FontFamily="{DynamicResource MonospaceFont}"
              FontSize="10"
              Foreground="{DynamicResource TextPrimary}" />
     ```
     and similarly for `RawPayloadHexPreview` (with `Foreground="{DynamicResource TextMonospace}"` and `FallbackValue='(No hex dump)'`).
- **Verify**:
  - `dotnet build source/Percolator.sln --no-restore --nologo -v q` (`0` errors)
  - `dotnet test source/Percolator.Simulator.Tests --no-restore --verbosity minimal`
