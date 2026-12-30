# Channel-Scoped Relay for File Transfer — Implementation Plan

> All 5 refinement lenses approved; implementation gate UNLOCKED.
> Full defect provenance: commit `e6ec2c42` (refined plan w/ analysis).

## Refinement Status Gate
- [x] Lens 1: Scope & Feature Slice Framing (Status: Approved)
- [x] Lens 2: Onion Architecture & Primitive Obsession (Status: Approved)
- [x] Lens 3: Threat Modeling & Security Posture (Status: Approved)
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design (Status: Approved)
- [x] Lens 5: Cross-Layer Infrastructure Alignment (Status: Approved)
- [x] Implementation Gate: UNLOCKED (All lenses approved)

---

## 1. Defect

`ChatViewModel.SendFileAsync` → `FileTransferActionHandler.InitiateTransferAsync` → `GrpcSwarmTrackerClient.AnnounceAsync` throws `InvalidOperationException` (`GrpcSwarmTrackerClient.cs:76`).

Chain: `AllocateRelayRendezvousAsync` is a null stub (`NetworkInterfaceEndpointDiscoveryPort.cs:114-120`) → announce gets null endpoint/credential → fallback selects `registrations.FirstOrDefault().Endpoint` (~:150) + `SelectMany(Bindings).FirstOrDefault()` owner (~:59) — **arbitrary** (no ORDER BY, `SqliteRelayRegistrationRepository.cs:37-51`) and can pair different endpoints **and personas** → `GetTransferCredentialAsync` fails `RELAY_NOT_LINKED`/`MAILBOX_BINDING_NOT_FOUND`/`TRANSFER_CREDENTIAL_FAILED` (`GrpcRelayProtocolClients.cs:565-604`), error swallowed → generic throw. Privacy: announce leaks swarm metadata to a non-channel relay and can borrow another persona's binding.

Relay feature flags are **not** the cause — standalone relay defaults `PERCOLATOR_RELAY__FEATURES=All` (`ServeEnvBinder.cs:54,169`), sim exchanges default `All`; the exception fires *before* any relay contact.

**Bundled defects fixed in-slice:**

| # | Defect | Fix |
|---|---|---|
| D1 | Sender/recipient announce to different arbitrary exchanges → swarm never forms (silent stall) | both resolve channel relay |
| D2 | `AcceptTransferAsync` persists `InFlight` before announce (452-476) → stuck session on failure | resolve+credential pre-mutation; cleanup post-failure |
| D3 | `InitiateTransferAsync` leaks tracker/runtime on `UploadBlobAsync` failure (303-352) | hoist `manifestDist` above announce |
| D4 | `RpcException`s escape unhandled; `InvalidOperationException` opaque | `DomainResult` port; mapped errors |
| D5 | `SwarmCoordinator` (~169,~196) + handler (617,771,797) unregisters lack endpoint + aren't best-effort | thread `handle.ExchangeEndpoint`/resolved endpoint |
| D6 | Inbound `PipeRendezvous` validates+dials sender's hint URI (`TransferSessionRuntime.cs:371-391`) → `BLOCKED_SSRF` before dial on cross-host same-identity | skip peer URI when `handle.ExchangeEndpoint != null`; dial it |
| D7 | `BlobDescriptor.RelayEndpointUri` validated w/ null anchor (`FileTransferPayloadHandler.cs:~104`) then dialed verbatim (`BlobStorageService.cs:206`) | drop validation; substitute resolved URI into `BlobReference` |
| D8 | `ChannelRelayResolver` dead: `RegisterRelayForChannel` never called → `UploadBlobAsync` always `CHANNEL_RELAY_UNAVAILABLE` (>48KB manifests + attachments) | map override → `IChannelRelayLookup` → `_defaultRelayEndpoint` |
| D9 | Populating `offer.RelayRendezvous` flips `relayOnlyActive` (`FileTransferActionHandler.cs:489`) → forces `RelayOnly`, kills WebRTC (`TransferSessionRuntime.cs:416-424`) — also changes the consented IP-disclosure profile. Trigger condition exists today: Desktop registers the discovery port with no `listenPort` (`DesktopSessionServiceCollectionExtensions.cs:62-64`) → `DiscoverLocalCandidatesAsync` returns `[]` (`NetworkInterfaceEndpointDiscoveryPort.cs:36-42`) → empty `DirectCandidates` | leave unpopulated |
| D10 | `IChannelRelayResolver` `Uri?` primitive round-trip (`BlobStorageService.cs:91`, `TransportDispatcher.cs:~466`) | retype `RelayEndpoint?` |
| D11 | `AcquireAnnounceCredentialAsync` nullable triplet; `SwarmTrackerClient` repo deps; `ValidatePeerEndpointAsync`+`IRelayDirectory` dead | delete |
| D12 | `SendFileAsync` failures silent (`LogWarning` only) | `IToastService` + try/catch |

## 2. Design Contract

- **Authority**: channel relay = `RelayIdentityId` (canonical, scopes `ChannelId.DeterministicForDirect`) → registration `Endpoint`; `RelayEndpoint` = dial hint fallback only. Swarm state is per-relay-instance (`InMemorySwarmTrackerRegistry`) — **identity match matters, not endpoint-string match**.
- **All coordination endpoints resolve locally** (announce, credential, pipe, blob, unregister). Peer URIs (`offer.RelayRendezvous`, `signal.PipeEndpointUri`, `BlobDescriptor.RelayEndpointUri`) are never dialed → SSRF by construction.
- Credentials persona-scoped: sender ↔ sender persona, leecher ↔ leecher persona.

**New port** — `Percolator.Domain/Channels/Ports/IChannelRelayLookup.cs`:

```csharp
public interface IChannelRelayLookup
{
    ValueTask<DomainResult<RelayEndpoint>> ResolveRelayAsync(ChannelId channelId, CancellationToken ct = default);
}
```

Precedence: (a) `channel.RelayIdentityId` ≠ null → `IRelayRegistrationRepository.GetByIdAsync` → `registration.Endpoint`; (b) else `channel.RelayEndpoint`; (c) else `DomainResult.Failure("CHANNEL_RELAY_UNAVAILABLE")`. Lookup order: `GetDirectByIdAsync` → `GetGroupByIdAsync`. Never arbitrary.

Facts: `DirectChannel.Activate` requires `RelayEndpoint` only (`MISSING_RELAY_ENDPOINT`, `DirectChannel.cs:110-127`); `GroupChannel.CreateGenesis` permits both null (`:76-95`) → steps (b)/(c) exist. `SaveAsync` dedupes by `RelayIdentityId` (`:90-95`), last-write-wins → `registration.Endpoint` = freshest registered dial address. Port lives in `Domain.Channels.Ports` (not `Application.Ports` — `Apps.FileTransfer` → `PluginSdk` → `Domain` only). Resolution precedent: `ChatPayloadHandler.GetChannelRelayEndpointAsync` (`ChatPayloadHandler.cs:138-148`) — reads dial hint only; registration-backed endpoint preferred here.

**Reworked port** — `IDistributedTrackerPort`:

```csharp
ValueTask<DomainResult<SwarmAnnounceResult>> AnnounceAsync(
    SwarmRendezvousId rendezvousId, EphemeralSwarmPeerId ephemeralPeerId, SwarmPeerRole role,
    RelayEndpoint relayEndpoint, RelayTransferCredential transferCredential, CancellationToken ct = default);
ValueTask<DomainResult> UnregisterAsync(
    SwarmRendezvousId rendezvousId, EphemeralSwarmPeerId ephemeralPeerId,
    RelayEndpoint relayEndpoint, CancellationToken ct = default);
```

Contract: `null!` → `ArgumentNullException.ThrowIfNull` (programmer error); operational failures (`RpcException`, `FormatException` on base64 `credential.Token`) → `DomainResult.Failure`. Both endpoint params were optional (`= null`) — now required; compiler migrates every caller. `handle.ExchangeEndpoint` originates from `SwarmAnnounceResult.ExchangeEndpoint` via `StartOrUpdateSessionAsync` (~`:327`, set `:1793`) — non-null for all runtime-started sessions.

**Initiate order**: `resolve → credential → upload (manifestDist) → announce → persist → runtime → send` — credential before upload (fail fast before encrypting >48KB); upload before announce (no tracker/runtime leak).

**Accept order**: `resolve → credential → AcceptTransfer+persist → announce → runtime` — credential pre-mutation (failure leaves `PendingConsent`); announce post-persist (role needs `IsDownloadComplete`); announce failure → `StopSessionAsync` + `MarkFailed` (mirrors sendResult path ~387-393).

## 3. Implementation Sequence

Compile-atomic steps — each lands green; port signatures + call sites change together.

### Step 1 — Lookup foundation (new files + DI)

- **`Percolator.Domain/Channels/Ports/IChannelRelayLookup.cs`** — port above.
- **`Percolator.Infrastructure/Channels/ChannelRelayLookup.cs`** — impl over `IChannelRepository` + `IRelayRegistrationRepository` (both singletons).
- **`SqliteServiceCollectionExtensions.cs`** — `services.TryAddSingleton<IChannelRelayLookup, ChannelRelayLookup>()` next to `IRelayRegistrationRepository` (:211) / `IChannelRepository` (:235). Shared by Desktop, Simulator, `TestPersonaNode`.

### Step 2 — `IChannelRelayResolver` retype + rewire (lockstep)

- **`Percolator.Application/Ports/IBlobStoragePorts.cs:43`** — `ResolveRelayForChannelAsync → ValueTask<RelayEndpoint?>`; `RegisterRelayForChannel(ChannelId, RelayEndpoint)`. (`IChannelRelayResolver` registered `InfrastructureServiceCollectionExtensions.cs:207`.)
- **`Percolator.Infrastructure/Plugins/BlobStorage/ChannelRelayResolver.cs`** — map → `ConcurrentDictionary<ChannelId, RelayEndpoint>`; ctor `ChannelRelayResolver(IChannelRelayLookup? lookup = null, RelayEndpoint? defaultRelayEndpoint = null)` — optional params let standalone `AddBlobStorageInfrastructure()` (`RelayBlobClientTests:~180`) resolve `lookup=null` → falls to `_defaultRelayEndpoint` → null (preserves today); `[ActivatorUtilitiesConstructor]` only if a second ctor kept. Chain: map → lookup → `_defaultRelayEndpoint`.
- **`Percolator.Application/Services/BlobStorageService.cs:~83-96`** — drop `RelayEndpoint.Create(relayUri.ToString())`; use endpoint directly; `endpoint.ToUri()` at `RelayBlobClient` boundary.
- **`Percolator.Infrastructure/Transport/TransportDispatcher.cs:~460-466`** — drop `RelayEndpoint.FromUri(relayUri)`.
- **Test ripples**: `ChannelRelayResolverTests`, `BlobStorageServiceTests` double, `TransportDispatcherTests.cs:106` `StubChannelRelayResolver`.

### Step 3 — Tracker port rework (atomic w/ all call sites)

- **`IDistributedTrackerPort`** — signatures above.
- **`GrpcSwarmTrackerClient.cs`** — delete `IRelayRegistrationRepository`/`IRelayTransferCredentialClient` ctor deps, `ResolveExchangeUriAsync`, and internal credential acquisition; `ThrowIfNull` endpoint+credential; wrap RPC + `Convert.FromBase64String` in catch → `DomainResult.Failure`; `UnregisterAsync` same shape. Registration at `SqliteServiceCollectionExtensions` unchanged (DI-transparent).
- **`Percolator.Apps.FileTransfer/Features/SwarmCoordination/SwarmCoordinator.cs`** — `EvaluateSeedingRetentionAsync` (:131) + `CheckSeedRatioCompletionAsync` (:173) gain `RelayEndpoint exchangeEndpoint`; unregister becomes best-effort (swallow `DomainResult` failure / catch).
- **`Percolator.Apps.FileTransfer/Features/Runtime/TransferSessionRuntime.cs`** —
  - Call sites: pass `handle.ExchangeEndpoint` to coordinator methods; `UnregisterBestEffortAsync`/`AnnounceSeederBestEffortAsync` adapt to `DomainResult` port.
  - **D6 fix** (~:366-391, `IceSignalKind.PipeRendezvous`): keep DTLS fingerprint check (~:357, independent of URI); when `handle.ExchangeEndpoint != null` skip `ValidatePeerEndpointAsync` + `RelayEndpointFromEndpointUri(signal.PipeEndpointUri)` → `ConnectViaTransferPipeAsync(…, handle.ExchangeEndpoint, signal.PipeToken, isTlsServer: false)`; `ExchangeEndpoint == null` → legacy validate+dial fallback (preserves SSRF tests). Sender still emits `signal.PipeEndpointUri` (`:484-492`) — recipient ignores it.
- **`FileTransferActionHandler.cs`** — inject `IChannelRelayLookup`; **delete `AcquireAnnounceCredentialAsync`** (`:824-848`, nullable triplet → two `DomainResult` steps):
  - `InitiateTransferAsync` (~295-393): `lookup.ResolveRelayAsync(channelId)` → fail → return; `GetTransferCredentialAsync(endpoint, localInitiator)` → fail → return; hoist `manifestDist` block (~334-361) above announce; announce Seeder w/ endpoint+credential → `DomainResult` failure → `StopSessionAsync`+`MarkFailed`; keep `offer.RelayRendezvous = null`.
  - `AcceptTransferAsync` (~452-593): resolve+credential before `session.AcceptTransfer`/`SaveSessionAsync`; announce post-persist; failure → `StopSessionAsync`+`MarkFailed`.
  - `ResumeTransferAsync` (~663): resolve via `transportContext.ChannelId` → same shape.
  - Unregister sites (:617, :771, :797): `lookup.ResolveRelayAsync(transportContext.ChannelId)` → pass endpoint (ChannelId persisted — `FileTransferEntities.cs:72`, no schema change); wrap best-effort (log, don't propagate).
- **`INetworkEndpointDiscoveryPort` + `NetworkInterfaceEndpointDiscoveryPort.cs:114-120`** — delete `AllocateRelayRendezvousAsync`; test doubles updated. (Port registered `DesktopSessionServiceCollectionExtensions.cs:62` — unchanged.)
- **Test doubles**: `TestDoubles.cs` `INetworkEndpointDiscoveryPort`/`IDistributedTrackerPort` fakes.
- **DI**: `FileTransferActionHandler`/`FileTransferPayloadHandler` are `AddScoped` in `AddFileTransferApp` — ctor changes auto-resolve (handler gains `IChannelRelayLookup`, loses nothing; payload handler swaps `IRelayDirectory` → `IChannelRelayLookup`). `GrpcSwarmTrackerClient` ctor-dep removal is DI-transparent. Simulator resolves the same handler (`PersonaNodeFacade.cs:634-750`) via shared extensions.

### Step 4 — Ingress handler

- **`FileTransferPayloadHandler.cs`** — inject `IChannelRelayLookup` (was `IRelayDirectory` — **remove** dep + `ValidatePeerEndpointAsync`, dead once block dropped). `context.ChannelId` supplied at ingress (`:70-71`); `BlobDownloadRequest` has no `ChannelId` (`BlobTransferModels.cs:23`) → substitute at call site, not the model:
  - `HandleOfferAsync` (~:100-111): delete `BlobDescriptor.RelayEndpointUri` `ValidatePeerEndpointAsync` block (never dialed → nothing to guard; differing URI = legitimate alternate dial hint).
  - `ResolveManifestAsync` (~:205): substitute `resolvedEndpoint.ToUri().ToString()` (`percolator://host:port` — what `RelayBlobClient`/`IPeerGrpcChannelFactory` consumes) into constructed `BlobReference`; blob id + crypto params still from descriptor; foreign-relay descriptor → clean blob-not-found.
  - `EvaluateRelay` blocklist on `offer.RelayRendezvous` stays (inert while null).

### Step 5 — UX surfacing

- **`ChatViewModel.cs`** — `SendFileAsync`/`AcceptTransferAsync`: on `result.IsFailure` → `_toastService.Show(…, ToastKind.Error)` + defensive try/catch mirroring `SendMessageAsync` (:728-734); keep `LogWarning` w/ full `Error.Code`/`Description`.

### Step 6 — Tests (per §4 matrix)

- New: `ChannelRelayLookupTests` (precedence × direct/group); updated `ChannelRelayResolverTests`; `GrpcSwarmTrackerClient` contract tests; handler Initiate/Accept/Resume/unregister (incl. **original-bug regression**: 2 registrations, diff endpoints → captured announce = channel endpoint + sender-owner credential); `SwarmCoordinator` endpoint+fault-tolerance; `TransferSessionRuntime` PipeRendezvous cross-host + `ExchangeEndpoint==null` fallback + DTLS-mismatch reject; `FileTransferPayloadHandler` descriptor-substitution + `relayOnlyActive`/`DirectPreferred` regression (asserts live in handler tests — `relayOnlyActive` is computed in `AcceptTransferAsync`).
- Ripple updates: doubles + stubs listed per-step; `RelayBlobClientTests` unchanged (optional-ctor behavior); `TransferSessionRuntimeTests.cs:649` `ValidateScopes` catches missed DI.

## 4. Non-Changes (Lens-1 scope)

- **Deferred excision review**: `ConnectRelayPipeAsync`, `RelayPipeToken`, `RelayRendezvousDescriptor`, `RelayRendezvous` proto field, `ft` `RelayEndpointUri`/`RelayPipeToken` columns — dormant; no compat constraint (no users) but zero in-slice benefit.
- `relayOnlyActive` predicate semantics — inert while descriptor null.
- `BlobStorageService.DownloadBlobAsync` internals — caller substitutes URI; chat-attachment downloads untouched.
- Explicit relay-only mode (future routing flag, not descriptor inference); announce-less relay-less fallback (fail-fast instead); relay-side code; proto; schema.

## 5. Invariants Preserved

- PipeRendezvous DTLS fingerprint pin (`FixedTimeEquals` vs pinned session cert) — checked before/independent of removed validation.
- Blob integrity: AEAD `DecryptStreamAsync` w/ descriptor keys; `CiphertextSha256`/`BlobId` → Merkle-root binding.
- `MaxRemoteManifestBlobBytes` (8MB) download bound; `MaxBlobSizeBytes` (100MB) upload bound; relay rate limits unchanged.
- CSPRNG nonces (`SwarmRendezvousId`, `EphemeralSwarmPeerId`, `PipeRendezvousToken`) per `INV-STANDARD-CRYPTO-ONLY`; persona-scoped credentials; `EvaluateRelay` blocklist; `TrustedEndpointValidator` unchanged elsewhere (`ChatPayloadHandler`, `ExchangeEndpoint==null` fallback).

## 6. Parallelization

- **Track A** (land first): Steps 1-2 — lookup + resolver (B/C depend on port).
- **Track B**: Step 3 — tracker port + orchestration.
- **Track C** (independent of B): Steps 4-5 — ingress + UX.
- Step 6 follows each track's step.

## 7. Verification

- `dotnet build` per step; run `Percolator.Apps.FileTransfer.Tests` + `Percolator.Infrastructure.Tests` (+ `Percolator.Application.Tests`) after each track.
- E2E: Desktop ↔ Simulator persona over WSL relay — original repro (paperclip → send → transfer proceeds), incl. mixed loopback+LAN-IP registrations.
