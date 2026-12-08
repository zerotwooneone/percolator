# Percolator.Simulator - Architectural Specification & Greenfield Implementation Plan

**Target Deployable**: `Percolator.Simulator` (.NET 10 Avalonia Desktop / Headless CLI)  
**Spec References**: [`ui-design.md`](ui-design.md) | MVVM & State: [`ViewModel.spec.md`](../Percolator.Desktop/spec/ViewModel.spec.md), [`UiStateService.spec.md`](../Percolator.Desktop/spec/UiStateService.spec.md), [`R3.spec.md`](../Percolator.Desktop/spec/R3.spec.md), [`View.spec.md`](../Percolator.Desktop/spec/View.spec.md), [`CodeBehind.spec.md`](../Percolator.Desktop/spec/CodeBehind.spec.md)

> [!NOTE] Non-Regulatory Tooling Disclaimer
> `Percolator.Simulator` is an engineering developer tool, interactive relay-mediated protocol workbench, and headless integration test harness. It is **NOT** part of the formal medical device QMS (FDA 21 CFR 820.30 / IEC 62304) software item deliverables and does not contain `SYS-*` or `DEP-*` regulatory tags.

---

> [!CAUTION] Mandatory AI Implementer Escalation Directive
> If at any point during implementation an unforeseen architectural conflict, missing domain/application API, breaking interface change, ambiguous behavior, or missing dependency is discovered that is not explicitly covered by this document, **the implementing AI MUST STOP and ask the user for clarification before proceeding**. Under no circumstances should an implementer invent synthetic shortcuts, mock transports, RAM-peeking bypasses, in-memory service-locator hacks (`_worldState`), or ad-hoc workarounds that compromise node isolation.

---

> [!IMPORTANT] Unit Testing & AI Token Efficiency Policy
> `Percolator.Simulator` is an engineering QA testbench, not a customer-facing production binary. To preserve AI tokens and avoid fragile test bloat:
> 1. **DO NOT write unit tests** for UI views, Avalonia controls, ViewModels, dialogs, or thin glue facades.
> 2. **NO brittle mocking tests**: Do not write mocks or unit tests for UI state services unless verifying complex algorithmic math (e.g., packet drop distribution).
> 3. **Verification Primary Gate**: Simulator correctness is verified via **clean compilation/build checks** and **end-to-end scenario execution** (`ScenarioRunnerService` and headless JSON runner in SIM-006). Do NOT invent ad-hoc test suites for simulator components.

---

## 1. Purpose and Layer Boundary

`Percolator.Simulator` is an out-of-process developer workbench and integration test executable hosting multiple isolated Percolator **Sovereign Exchanges (Relays)** and **Pure-Client Personas** over authentic localhost/LAN TLS 1.3 HTTP/2 gRPC sockets.

- **In Scope:**
  - Multi-host lifecycle orchestration for Sovereign Exchanges (Kestrel HTTP/2 TLS 1.3 servers leasing canonical ports `5100-5199` via `IPortReservationService`) and pure-client Personas (zero listening ports; real `OutboxDispatchHost` + `RelayMailboxDrainHost` + `DrainScheduler` background loops).
  - Multi-Exchange linking (Option 3A: `0..N` linked Exchanges per Persona with isolated Exchange-scoped conversations, blinded routing tokens, and drain streams).
  - Interactive 4-pane IDE workbench UI ([`ui-design.md`](ui-design.md)): 1:1 X3DH/Double Ratchet chat, TOFU moderation, rich chat actions (replies, edits, reactions, tombstones, disappearing message TTLs, encrypted blob attachments), E2E peer introductions, P2P swarm file transfer, profile/avatar sync & reroll, Group V2 epochs & member eviction, Exchange policy hot-reload & registration moderation, Exchange mailbox queue tamper chaos, Virtual Clock advancement, and global network chaos/pause.
  - Real wire-level gRPC telemetry interception, unencrypted fast SQLite per-node persistence, automated UI Scenario Presets, and headless `--replay` CLI execution for Scenarios `02`-`06` and `08`.
- **Out of Scope & Prohibited:**
  - Production desktop client code (`Percolator.Desktop`), direct P2P persona listening ports, mock cryptographic math engines (must execute real `SignalCryptoEngine` / `ZkgroupCryptographyService`), cross-node RAM peeking, in-memory mock transports, and production SQLCipher unlock ceremonies.
  - Legacy Peer Discovery (`Features/DiscoverySimulation/*`, `07-peer-discovery.json`) is permanently retired.

---

## 2. Architectural Invariants and Encapsulation Rules

1. **`INV-SIMULATOR-HOST-ISOLATION` (Zero RAM Peeking & Zero WorldState Lookup):**
   - Each simulated Exchange or Persona executes inside its own isolated `IHost` / `WebApplication` with a dedicated scoped DI container and independent SQLite database (`cache=shared;mode=memory` or node-scoped temp file).
   - Coordinators, hosts, and ViewModels MUST NEVER resolve another node's `IServiceProvider` or inspect another node's in-memory state.
   - Any access to `_worldState.GetPersonaHost(...)`, `FindPersonaHostByIdentity(...)`, or cross-node `Services.CreateScope()` is a **fatal architectural violation**. All inter-node interaction MUST traverse real gRPC/TLS sockets and Exchange mailboxes.
2. **`INV-SIMULATOR-PURE-CLIENT-PERSONA` (Zero Listening Ports on Personas):**
   - Personas are strictly outbound pure clients (`OutboxDispatchHost` + `DrainScheduler`).
   - Only Sovereign Exchanges bind Kestrel listening sockets, and they MUST lease ports via canonical `IPortReservationService` (`5100-5199`).
3. **`INV-SIMULATOR-OPAQUE-EXCHANGE` (Blind Relay Zero-Knowledge Boundary):**
   - Exchange inspector views and query services MUST surface only opaque ciphertext metadata (`[EncryptedPackage: N bytes]`, blinded routing tokens, TTLs, OPK counts, group ledger epochs) and MUST NEVER attempt to decrypt envelopes or resolve Persona display names from Exchange state.
4. **`INV-SIMULATOR-FREE-THREADED-STATE` (Spec-Compliant MVVM & Free-Threaded State Services):**
   - State shared across $\ge 2$ ViewModels lives exclusively in free-threaded UI State Services adhering to [`UiStateService.spec.md`](../Percolator.Desktop/spec/UiStateService.spec.md) (`[UISS-001]`-`[UISS-010]`): zero `Avalonia.Threading` coupling, lock-protected state with out-of-lock `ReactiveProperty` publication, `ISynchronizedView` / `ReadOnlyReactiveProperty<T>` projections, and deterministic `Dispose()`.
   - All ViewModels adhere to [`ViewModel.spec.md`](../Percolator.Desktop/spec/ViewModel.spec.md) (`[VM-001]`-`[VM-019]`) and [`R3.spec.md`](../Percolator.Desktop/spec/R3.spec.md) (`[R3-001]`-`[R3-014]`): zero Avalonia UI types, zero `IServiceProvider` injection, non-nullable constructor DI, `.ObserveOnUIThread()` + `.AddTo(ref Bag)`, and compiled XAML bindings (`[VIEW-001]`).
5. **`INV-SIMULATOR-DUAL-MODE` (Interactive Workbench & Headless Harness Parity):**
   - Core protocol scenarios MUST execute through the exact same `IPersonaNodeFacade` and `IExchangeNodeFacade` abstractions in both the interactive UI and the headless `--replay` CLI runner.


---

## 5. Future Epic: PQXDH (ML-KEM-1024) Post-Quantum Handshake (`PQXDH-001` through `PQXDH-004A`)

> **Prerequisite**: Complete `SIM-015A` first so PQXDH is built on top of a 100% green solution and real-network Simulator regression suite. Target the current codebase as-is (`HandshakeService` and `BlindedRoutingToken`-keyed `RelayHostedPreKeyBundle`).
> **Interop Ground Truth**: Native `libsignal` ML-KEM-1024 (Kyber-1024) is **already compiled, Release-built, tested (41/41 passing), and vendored** in `source/vendor/Signal.Interop/`. Read `source/vendor/Signal.Interop/readme.md` for signatures—do **not** use reflection. **Confirmed native ciphertext size is `1569` bytes (`0x08` prefix + 1,568 bytes)**; `outCiphertext1568` in `SignalCrypto.cs` is a stale parameter name only—always use the `SignalCrypto.MlKem1024*Length` constants:
> ```csharp
> SignalCrypto.MlKem1024SecretKeyLength    // 3169 (0x08 prefix + 3168 bytes)
> SignalCrypto.MlKem1024PublicKeyLength    // 1569 (0x08 prefix + 1568 bytes)
> SignalCrypto.MlKem1024CiphertextLength   // 1569 (0x08 prefix + 1568 bytes)
> SignalCrypto.MlKem1024SharedSecretLength // 32
> SignalCrypto.MlKem1024GenerateKeyPair(Span<byte> outSecretKey3169, Span<byte> outPublicKey1569)
> SignalCrypto.MlKem1024Encapsulate(ReadOnlySpan<byte> publicKey1569, Span<byte> outCiphertext1569, Span<byte> outSharedSecret32)
> SignalCrypto.MlKem1024Decapsulate(ReadOnlySpan<byte> secretKey3169, ReadOnlySpan<byte> ciphertext1569, Span<byte> outSharedSecret32)
> ```
> **Signal PQXDH Spec (`libsignal` + `Signal-Server` `keys.proto` + `session-flow.md` §3.1) & Hard-Break Rules**:
> - **Hard break (no classical X3DH fallback, no EF migrations)**: PQXDH is mandatory; delete classical `DeriveX3dhMasterSecret` in favor of `DerivePqxdhMasterSecret` so zero non-PQ handshake path remains. Keep existing class/record names (`X3dhAgreement`, `X3dhInitiatorResult`)—do **not** rename them.
> - **PQ signature (`EncodeKEM(x) == x`)**: `PqPreKeyPublicBytes` already includes `libsignal`'s `0x08` prefix (1,569 bytes total). Sign/verify `sig_PQPK = Ed25519Sign(identityPrivateKey, pqPreKeyPublic.Span)` directly over the 1,569-byte buffer—do **not** double-prefix.
> - **Key derivation & AD**: `F = 0xFF × 32`, `IKM = F || DH1 || DH2 || DH3 || [DH4] || SS`, `SK = HKDF-SHA512(salt = 0^64, IKM, info = "PQXDH_CURVE25519_SHA-512_CRYSTALS-KYBER-1024", len = 32)`. `AD = IK_A (32) || IK_B (32) || PQPK_B (1569)` = **1,633 bytes**, applied **ONLY** to the initial 0-RTT handshake AEAD message (subsequent Double Ratchet messages keep their existing AD).
> - **ML-KEM implicit rejection**: `libsignal` ML-KEM-1024 decapsulation uses implicit rejection—decapsulating with a wrong key does **not** throw; it produces a pseudorandom `SS` that causes the subsequent 0-RTT AEAD decryption to fail with `HANDSHAKE_DECRYPT_FAILED`. Do not invent a separate decapsulation-failure error path.
> - **Last-resort `PQSPK` vs. `PQOPK`**: `PQOPK` pool size is `100`, low watermark `35`, with newest-wins eviction on the relay (mirroring ECC `OPK`s). `PQOPK`s are atomically deleted on dispense (Relay) and on decapsulate (Responder). Last-resort `PQSPK` is dispensed without deletion when `PQOPK`s are exhausted and uses multi-generation retention (`PrunePqSignedPreKeysAsync(..., minRetainedCount = 3)`, never deleting the current generation, mirroring ECC `SPK`).

---

### Ticket `PQXDH-001` — Post-Quantum Handshake Domain Contracts (`Percolator.Domain`)

- **Dependencies**: `SIM-015A`.
- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.Domain.Tests` **ONLY**. Do **not** edit `Application`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*` (downstream compile breakage is expected and owned by later tickets).
- **Must Compile & Pass Testing**: `Percolator.Domain` and `Percolator.Domain.Tests` **ONLY** (`dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore`).
- **Zero Primitive Obsession & Stop-and-Ask**: Zero naked `byte[]`, `Guid`, or raw `uint` PQ key IDs on Domain ports/records. Keep `X3dhAgreement` and `X3dhInitiatorResult` names unchanged.
- **Concrete Changes**:
  1. **New Value Objects (`Percolator.Domain/Security/ValueObjects/` & `Percolator.Domain/Identities/ValueObjects/`)**:
     - `PqPreKeyId` (`readonly record struct PqPreKeyId(uint Value)`, matching `SignedPreKeyId`).
     - `[ByteArray]` value objects: `PqPreKeyPublicBytes` (1,569 bytes), `PqPreKeyPrivateBytes` (3,169 bytes, `ISensitiveSecret` with `Zeroize()`), `PqKemCiphertextBytes` (1,569 bytes), `PqSharedSecretBytes` (32 bytes, `ISensitiveSecret` with `Zeroize()`).
  2. **Update `ICryptoEngine` (`Percolator.Domain/Security/Ports/ICryptoEngine.cs`)**:
     - Delete `DeriveX3dhMasterSecret` and replace with `SharedSecret DerivePqxdhMasterSecret(ReadOnlySpan<byte> dh1, ReadOnlySpan<byte> dh2, ReadOnlySpan<byte> dh3, ReadOnlySpan<byte> dh4OrEmpty, ReadOnlySpan<byte> pqSharedSecret)`.
     - Add `(PqPreKeyPrivateBytes PrivateKey, PqPreKeyPublicBytes PublicKey) GeneratePqPreKeyPair()`, `(PqKemCiphertextBytes Ciphertext, PqSharedSecretBytes SharedSecret) PqKemEncapsulate(PqPreKeyPublicBytes publicKey)`, and `PqSharedSecretBytes PqKemDecapsulate(PqPreKeyPrivateBytes privateKey, PqKemCiphertextBytes ciphertext)`.
  3. **Exact Positional Record & Method Signatures**:
     - `PreKeyBundle` (`Percolator.Domain/Identities/ValueObjects/PreKeyBundle.cs`):
       ```csharp
       public sealed record PreKeyBundle(
           DeviceId DeviceId,
           IdentityKey IdentityKey,
           DhPublicKey SignedPreKey,
           DeviceLinkProof SignedPreKeySignature,
           SignedPreKeyId SignedPreKeyId,
           PqPreKeyId PqPreKeyId,
           PqPreKeyPublicBytes PqPreKeyPublic,
           DeviceLinkProof PqPreKeySignature,
           DhPublicKey? OneTimePreKey = null,
           uint OneTimePreKeyId = 0);
       ```
     - `HandshakeHeader` (`Percolator.Domain/Security/ValueObjects/HandshakeHeader.cs`):
       ```csharp
       public sealed record HandshakeHeader(
           IdentityKey SenderIdentityKey,
           DhPublicKey SenderEphemeralKey,
           uint SignedPreKeyId,
           uint? OneTimePreKeyId,
           PqPreKeyId PqPreKeyId,
           PqKemCiphertextBytes PqKemCiphertext);
       ```
     - `X3dhInitiatorResult` & `X3dhAgreement` (`Percolator.Domain/Security/X3dhAgreement.cs`):
       ```csharp
       public sealed record X3dhInitiatorResult(
           SharedSecret MasterSecret,
           DhPublicKey EphemeralPublicKey,
           IdentityKey InitiatorIdentityKey,
           uint? OneTimePreKeyIdUsed,
           PqPreKeyId PqPreKeyIdUsed,
           PqKemCiphertextBytes PqKemCiphertext,
           EphemeralPrivateKey? EphemeralPrivateKey = null);

       public static DomainResult<X3dhInitiatorResult> Initiate(
           ReadOnlySpan<byte> initiatorIdentityPrivateKey,
           IdentityKey initiatorIdentityPublicKey,
           PreKeyBundle remoteBundle,
           ICryptoEngine cryptoEngine);

       public static DomainResult<SharedSecret> Receive(
           ReadOnlySpan<byte> receiverIdentityPrivateKey,
           ReadOnlySpan<byte> receiverSignedPreKeyPrivateKey,
           ReadOnlySpan<byte> receiverOneTimePreKeyPrivateKeyOrEmpty,
           PqPreKeyPrivateBytes receiverPqPreKeyPrivateKey,
           IdentityKey initiatorIdentityKey,
           DhPublicKey initiatorEphemeralKey,
           PqKemCiphertextBytes pqKemCiphertext,
           ICryptoEngine cryptoEngine);
       ```
       In `Initiate`, verify `Ed25519(IK_B, remoteBundle.PqPreKeyPublic.Span, remoteBundle.PqPreKeySignature.Span)` (failing with `INVALID_PQ_PREKEY_SIGNATURE`), call `PqKemEncapsulate`, compute `DerivePqxdhMasterSecret`, and zeroize `SS`. In `Receive`, call `PqKemDecapsulate`, compute `DerivePqxdhMasterSecret`, and zeroize `SS`.
     - `IPrivatePreKeyStore` (`Percolator.Domain/Identities/Ports/IPrivatePreKeyStore.cs`): Add `StoredPqPreKey(PqPreKeyId KeyId, PqPreKeyPrivateBytes PrivateKey, PqPreKeyPublicBytes PublicKey, DeviceLinkProof Signature, bool IsLastResort, DateTimeOffset CreatedAtUtc)` (returning **both** private and public halves so the responder can reconstruct `AD = IK_A || IK_B || PQPK_B`) and `PqPreKeyMaterial(PqPreKeyId KeyId, PqPreKeyPrivateBytes PrivateKey, PqPreKeyPublicBytes PublicKey, DeviceLinkProof Signature)`. Add `StorePqSignedPreKeyAsync`, `GetPqSignedPreKeyAsync(ownerId, deviceId, PqPreKeyId? keyId = null)`, `PrunePqSignedPreKeysAsync(ownerId, deviceId, DateTimeOffset olderThanUtc, int minRetainedCount = 3)`, `TryConsumePqOneTimePreKeyAsync(ownerId, deviceId, PqPreKeyId keyId)`, `StorePqOneTimePreKeysAsync`, `CountAvailablePqOneTimePreKeysAsync`, and `GetNextPqPreKeyIdAsync`.
     - `RelayHostedPreKeyBundle` (`Percolator.Domain/Delivery/Hosting/RelayHostedPreKeyBundle.cs`): Store last-resort `PqLastResortPreKey` + pool of `HostedPqOneTimePreKey`s; **verify Ed25519 signatures on `PQSPK` and every `PQOPK` at publish/replenish time** (consistent with existing `SPK` verification); apply newest-wins eviction on `PQOPK` replenishment (pool `100`); dispense 1 `PQOPK` (atomically deleting it) or fall back to `PQSPK` (without deleting it).
  4. **Unit Tests**: Update `Percolator.Domain.Tests` (including `X3dhAgreementTests` and `RelayHostedPreKeyBundleTests` for `PQOPK` consumption, `PQSPK` fallback, and invalid `PQPK` signature rejection).
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0` with `0` failures.

---

### Ticket `PQXDH-001A` — Domain PQXDH Self-Audit Gate

- **Dependencies**: `PQXDH-001`.
- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.Domain.Tests` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Domain` and `Percolator.Domain.Tests` **ONLY**.
- **Self-Audit Checklist**:
  1. `git grep -n "DeriveX3dhMasterSecret" -- source/Percolator.Domain/` returns **0 matches**.
  2. Zero naked `byte[]` or raw `uint` PQ key IDs on PQ ports/records.
  3. `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PQXDH-002` — PQXDH Pre-Key Maintenance & Handshake Orchestration (`Percolator.Application` & `Percolator.Apps.Chat`)

- **Dependencies**: `PQXDH-001A`.
- **Allowed Projects to Modify**: `Percolator.Application`, `Percolator.Application.Tests`, `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests` **ONLY**. Do **not** edit `Domain`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application`, `Percolator.Application.Tests`, `Percolator.Apps.Chat`, and `Percolator.Apps.Chat.Tests` (this layer and all layers below it).
- **Concrete Changes**:
  1. **`PreKeyMaintenanceService`**: Generate, sign (`Ed25519` over 1,569-byte `PqPreKeyPublicBytes`), store, publish, and replenish 1 last-resort `PQSPK` (rotated + pruned with `minRetainedCount = 3` on the same cadence as `SPK`) + pool of `100` single-use `PQOPK`s (low watermark `35`, mirroring ECC `OPK`).
  2. **`InboundHandshakeEnvelope` (`Percolator.Application/Ingress/InboundEnvelope.cs`)**: Add non-nullable `PqPreKeyId PqPreKeyId` and `PqKemCiphertextBytes PqKemCiphertext`.
  3. **`HandshakeService` (`Percolator.Application/Handshake/HandshakeService.cs`)**:
     - **Initiator encrypt (~L159–164)**: Switch associated data from `ReadOnlySpan<byte>.Empty` to `AD = initiatorIdentityPub (32) || remoteBundle.IdentityKey (32) || remoteBundle.PqPreKeyPublic (1569)` (1,633 bytes). Pack `PqPreKeyId` + `PqKemCiphertext` into `HandshakeHeader`.
     - **Responder decrypt (~L415–419)**: Look up PQ key via `TryConsumePqOneTimePreKeyAsync(ownerId, deviceId, envelope.PqPreKeyId)` first; if null, fall back to `GetPqSignedPreKeyAsync(ownerId, deviceId, envelope.PqPreKeyId)` (last-resort `PQSPK`, **not** deleted). Switch associated data from `ReadOnlySpan<byte>.Empty` to `AD = envelope.SenderIdentityKey (32) || localIdentityPub (32) || storedPqKey.PublicKey (1569)` (1,633 bytes). Run `X3dhAgreement.Receive` and zeroize `SS` + private key bytes. (Wrong PQ key triggers ML-KEM implicit rejection → `HANDSHAKE_DECRYPT_FAILED`.)
  4. **Unit Tests** (`NUnit` + `TestDoubles` fakes): Update `Percolator.Application.Tests` and `Percolator.Apps.Chat.Tests`; add focused tests for `PQOPK` single-use consumption, `PQSPK` last-resort reuse, and `AD` tamper rejection.
- **Acceptance Criteria**:
  - [x] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [x] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [x] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.
- **Outcome notes (affects PQXDH-003)**: The Application port `IRelayMailboxProvisioner.PublishPreKeyBundleAsync` now takes an additional `uint newPqOneTimePreKeyCount` parameter, and `RelayPreKeyStatus` carries a `uint PqOneTimePreKeyCount` positional field. The Infrastructure implementation `GrpcRelayMailboxProvisioner` was **not** updated here (out of scope) and therefore does not yet compile against the new port — PQXDH-003 owns that fix. Additionally, `PreKeyMaintenanceService` generates/stores the last-resort `PQSPK` locally but PQOPK generation/storage/publication depends on the Infrastructure provisioner implementation owned by PQXDH-003.

---

### Ticket `PQXDH-002A` — Application & Apps.Chat PQXDH Self-Audit Gate

- **Dependencies**: `PQXDH-002`.
- **Allowed Projects to Modify**: `Percolator.Application*`, `Percolator.Apps.Chat*` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application*`, and `Percolator.Apps.Chat*`.
- **Self-Audit Checklist**:
  1. [x] `git grep -n "ReadOnlySpan<byte>\.Empty" -- source/Percolator.Application/Handshake/HandshakeService.cs` returns **0 matches** (confirms empty AD is gone from both encrypt and decrypt). *(Passed — the absent-OPK private-key span was rewritten as target-typed `default` so no `ReadOnlySpan<byte>.Empty` literal remains.)*
  2. [x] All 3 test projects (`Domain.Tests`, `Application.Tests`, `Apps.Chat.Tests`) exit `0` with `0` failures. *(Passed: 290 / 218 / 160 tests.)*

---

### Ticket `PQXDH-003` — ML-KEM-1024 Crypto Engine, Wire Framing, Relay RPCs & SQLite Persistence (`Percolator.Infrastructure`)

- **Dependencies**: `PQXDH-002A`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Domain.IntegrationTests` **ONLY**. Do **not** edit `Domain`, `Application`, `Apps.*`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application*`, `Percolator.Apps.*`, `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, and `Percolator.Domain.IntegrationTests` (this layer and all layers below it).
- **Zero DLL Reflection & Hard-Break Rules**: Use `SignalCrypto.MlKem1024*Length` constants (`3169` / `1569` / `1569` / `32`). Update EF Core entities, `PercolatorDbContext.OnModelCreating`, and `SqlitePendingHandshakeRepository` cleanly using `IDbContextFactory<PercolatorDbContext>` — **zero EF migrations**.
- **Concrete Changes**:
  1. **`SignalCryptoEngine.cs`**: Implement `GeneratePqPreKeyPair`, `PqKemEncapsulate`, `PqKemDecapsulate` delegating directly to `SignalCrypto.MlKem1024*` (zeroizing secret buffers) and `DerivePqxdhMasterSecret` using `F = 0xFF × 32` + `HKDF.DeriveKey(HashAlgorithmName.SHA512, ...)` with info `"PQXDH_CURVE25519_SHA-512_CRYSTALS-KYBER-1024"`.
  2. **`session.proto` & `ProtobufSessionWirePacker.cs`**:
     - Add `uint32 pq_prekey_id = 6;` and `bytes pq_kem_ciphertext = 7;` to `HandshakeInvitationPackageProto` *(note: Percolator's custom `HandshakeInvitationPackageProto` uses field numbers 6/7, intentionally differing from Signal's `PreKeySignalMessage` 7/8 shown in `session-flow.md` §3.2)*.
     - In `ProtobufSessionWirePacker.UnpackHandshakeMessage`, reject missing `pq_prekey_id == 0` or `pq_kem_ciphertext.Length != 1569` with `new DomainError("PACKER_INVALID_PQ_PAYLOAD", ...)`.
  3. **`authenticated_relay.proto` (Exact Field Numbers)**:
     - Add `message PqPreKeyProto { uint32 key_id = 1; bytes public_key = 2; bytes signature = 3; }`.
     - `PublishPreKeyBundleRequest`: add `PqPreKeyProto pq_last_resort_prekey = 9;` and `repeated PqPreKeyProto pq_one_time_prekeys = 10;`.
     - `GetPreKeyStatusResponse`: add `uint32 pq_one_time_prekey_count = 4;`.
     - `PreKeyBundleProto`: add `uint32 pq_prekey_id = 7;`, `bytes pq_prekey = 8;`, and `bytes pq_prekey_signature = 9;`.
  4. **Relay Endpoints, Clients & SQLite Persistence**:
     - **`GrpcRelayMailboxProvisioner.cs` — broken port contract from PQXDH-002, must be fixed first**: the class no longer compiles against `IRelayMailboxProvisioner`. Implement the new signature `PublishPreKeyBundleAsync(PublicIdentityId, DeviceId, RelayEndpoint, MailboxTokenTriad, uint newOneTimePreKeyCount, uint newPqOneTimePreKeyCount, CancellationToken)` — generate/store/publish `newPqOneTimePreKeyCount` freshly generated PQOPKs **and** upload the current local last-resort `PQSPK` (id + 1,569-byte public key + Ed25519 signature, read from `SqlitePrivatePreKeyStore`) alongside the ECC material. Populate the new fourth positional field `uint PqOneTimePreKeyCount` in the `RelayPreKeyStatus` returned by `GetPreKeyStatusAsync` (mapped from `GetPreKeyStatusResponse.pq_one_time_prekey_count`). Note: `PreKeyMaintenanceService` (Application) already rotates/prunes the local `PQSPK` and passes both replenish counts — Infrastructure only honors them; likewise `DrainScheduler`/`RelayDirectoryService` already request `100`+`100` on first-connect seeding.
     - Update `AuthenticatedRelayEndpoint.cs` and `GrpcRelayPreKeyClient.cs` to publish, count, and dispense `PQOPK` (atomic delete) with fallback to `PQSPK` (retained).
     - **`SqlitePrivatePreKeyStore.cs`**: implement the full PQ surface of `IPrivatePreKeyStore` already defined in Domain — `StorePqSignedPreKeyAsync` (assigns and returns the next `PqPreKeyId`), `GetPqSignedPreKeyAsync` (returns an **owned clone** of the private key; the responder zeroizes its copy), `PrunePqSignedPreKeysAsync` (retain at least the newest 3 generations), `StorePqOneTimePreKeysAsync` (materials carry their own ids), `TryConsumePqOneTimePreKeyAsync` (atomic single-use delete-and-return), `CountAvailablePqOneTimePreKeysAsync`, and `GetNextPqPreKeyIdAsync` (returns `Task<PqPreKeyId>`; ids are allocated across **both** the signed and one-time tables so they never collide).
     - Update `SqliteRelayPreKeyRepository.cs` and `SqlitePendingHandshakeRepository.cs` (persist `PqPreKeyId` + `PqKemCiphertext` on pending handshakes; return both private and public PQ halves on responder lookup).
  5. **Tests**: Update `Percolator.Infrastructure.Tests` and `Percolator.Domain.IntegrationTests`; add real native ML-KEM-1024 + PQXDH handshake round-trip tests and `PACKER_INVALID_PQ_PAYLOAD` rejection test.
- **Acceptance Criteria**:
  - [x] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`. (290/290 passed)
  - [x] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`. (218/218 passed)
  - [x] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`. (160/160 passed)
  - [x] `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --no-restore` exits `0`. (396/396 passed)
  - [x] `dotnet test source/Percolator.Domain.IntegrationTests/Percolator.Domain.IntegrationTests.csproj --no-restore` exits `0`. (14/14 passed)

---

### Ticket `PQXDH-003A` — Infrastructure PQXDH Self-Audit Gate

- **Dependencies**: `PQXDH-003`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure*`, `Percolator.Domain.IntegrationTests` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: All Domain, Application, Apps.*, Infrastructure, and Domain.IntegrationTests projects.
- **Self-Audit Checklist**:
  1. `git grep -n "DeriveX3dhMasterSecret" -- source/Percolator.Infrastructure/` returns **0 matches**. ✅ (verified)
  2. All 5 test projects from `PQXDH-003` exit `0` with `0` failures. ✅ (verified — see PQXDH-003 acceptance)

---

### Ticket `PQXDH-004` — Simulator, Integration Tests & Full-Solution PQXDH Gate

- **Dependencies**: `PQXDH-003A`.
- **Allowed Projects to Modify**: `Percolator.ApplicationIntegrationTests`, `Percolator.Simulator`, `Percolator.Simulator.Tests`, `Percolator.Desktop*` (only if broken). Do **not** edit `Domain`, `Application`, `Apps.*`, or `Infrastructure` without stopping to ask.
- **Must Compile & Pass Testing**: **Entire solution** (`source/Percolator.sln`) + all 6 Simulator headless scenarios.
- **Concrete Changes**:
  1. Update `Percolator.Simulator` (`SimulatedPersonaHost.cs`, `PersonaCryptoStateReadModel`, `PersonaCryptoTabView`) to publish `PQSPK`/`PQOPK` and surface PQ pool counts.
  2. Update `Percolator.ApplicationIntegrationTests` (`TestPersonaNode.cs`, if needed) for PQXDH pre-key publishing.
  3. Run all 6 headless scenarios on Windows (`--framework net10.0-windows10.0.19041.0`) over real localhost TLS 1.3 gRPC (`02`, `03`, `04`, `05`, `06`, `08`).
  4. Run `dotnet test source/Percolator.sln --no-restore --verbosity minimal` — `0` failures.
- **Acceptance Criteria**:
  - [x] All 6 Simulator headless scenarios (`02`, `03`, `04`, `05`, `06`, `08`) pass 100% with `--framework net10.0-windows10.0.19041.0`. (each `[PASS]` / `ALL 1 SCENARIOS PASSED`, exit `0`)
  - [x] `dotnet test source/Percolator.sln --no-restore --verbosity minimal` exits `0` with `0` failed tests. (all 13 test assemblies green incl. ApplicationIntegrationTests 36/36 and Infrastructure.Tests 396/396)
- **Outcome notes**: `SimulatedPersonaHost` now generates a signed PQSPK at construction, stores it at startup, disposes it with the other key material, and includes PQ material in `CreatePreKeyBundle`. `PersonaCryptoStateReadModel` gained `ActivePqOneTimePreKeyCount` + `PqSignedPreKeyId` (optional positional fields), surfaced in `PersonaCryptoTabView` as a PQ pool gauge card. `ReplenishOneTimePreKeysAsync` replenishes both ECC and PQ pools (25/25) — via relay publish when linked, local generation otherwise. `AddConnectionDialogViewModel` (Desktop) seeds 20/20 ECC/PQ OPKs. `TestPersonaNode` and the Desktop.Tests `FakeRelayMailboxProvisioner` updated for the extended publish signature.

---

### Ticket `PQXDH-004A` — Final PQXDH Verification & Hygiene Gate

- **Dependencies**: `PQXDH-004`.
- **Allowed Projects to Modify**: None (audit gate only; fix only if gate fails).
- **Must Compile & Pass Testing**: Entire solution (`source/Percolator.sln`) + all 6 Simulator scenarios.
- **Self-Audit Checklist**:
  1. `git grep -n "DeriveX3dhMasterSecret" -- source/` returns **0 matches**. ✅ (verified for code: `git grep -- "source/*.cs" "source/*.proto"` returns 0 matches; the only remaining occurrences are this plan document's own historical ticket text and audit command lines)
  2. `dotnet test source/Percolator.sln --no-restore --verbosity minimal` exits `0` with `0` failures. ✅ (verified in PQXDH-004)
  3. `git status` confirms zero 0-byte, `.new`, `.bak`, or stray files. ✅ (verified — only intended modified files, no strays)


