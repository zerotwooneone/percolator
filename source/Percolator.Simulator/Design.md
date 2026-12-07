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

## 3. Key Technical Design Choices

1. **`DEC-OUT-OF-PROCESS-SIMULATOR`**: Independent executable keeps `Percolator.Desktop` free of mock transport hooks and simulator DI bloat.
2. **`DEC-REAL-STACK-EXECUTION`**: Simulated nodes execute authentic `Percolator.Domain`, `Percolator.Application`, and `Percolator.Infrastructure` pipelines over loopback TLS 1.3 HTTP/2 gRPC.
3. **`DEC-SIMULATOR-FAST-SQLITE-PERSISTENCE`**: Configures unencrypted SQLite (`VaultStorageOptions { UseEncryption = false }`) per node so nodes boot instantly while exercising full production relational schemas and CQRS queries.
4. **`DEC-SIMULATOR-UI-STATE-SERVICES`**: Replaces legacy `ISimulatorStateBus`, `ISelectionStateService`, `SimulatedWorldStateService`, and global RAM-peeking coordinators with four free-threaded UI State Services (`ISimulatorTopologyStateService`, `ISimulatorNetworkControlStateService`, `IProtocolTelemetryStateService`, `INotificationToastStateService`) and node facades (`IPersonaNodeFacade`, `IExchangeNodeFacade`).
5. **`DEC-SIMULATOR-GRPC-WIRE-INTERCEPTION`**: Lightweight gRPC `Interceptor` instances attached to client channel factories and server Kestrel pipelines intercept RPCs to enforce global traffic pause, inject latency/jitter/packet-drop faults, and emit structured wire telemetry events (`ProtocolTelemetryEvent`) into `IProtocolTelemetryStateService`.

---

## 4. Implementation Plan (`CRYPTO-001` through `SIM-015A`)

> [!IMPORTANT] Strict Layer-Scope Guardrail (All Tickets)
> Modify **ONLY** the projects explicitly listed in a ticket's **Allowed Projects to Modify / Compile Scope**. Only layers at or below the current step must compile and pass tests. Do **NOT** edit downstream layers during an inner-layer ticket—downstream compile breakage is expected and owned by later tickets.
> **Zero DLL Reflection Rule**: NEVER write a script, console app, or reflection snippet to inspect `Signal.Interop.dll`. Its complete C# API is documented in `source/vendor/Signal.Interop/readme.md`—read that file if you need a signature.

```mermaid
flowchart TD
    C1["CRYPTO-001: Real libsignal Group V2 & Sender Keys — Domain"]
    C1A["CRYPTO-001A: Domain Crypto Self-Audit Gate"]
    C2["CRYPTO-002: Real libsignal Group V2 & Sender Keys — Application & Apps.Chat"]
    C2A["CRYPTO-002A: Application & Apps.Chat Crypto Self-Audit Gate"]
    C3["CRYPTO-003: Real libsignal Signal.Interop Wiring — Infrastructure"]
    C3A["CRYPTO-003A: Replace Hand-Rolled BigInteger X25519 in SignalCryptoEngine"]
    C3B["CRYPTO-003B: Infrastructure Real-Crypto Self-Audit Gate"]
    I1["INFRA-001: Standardize All 19 SQLite Repos to IDbContextFactory (repository.spec.md)"]
    I1A["INFRA-001A: Repository Spec & Deadlock Self-Audit Gate"]
    C4["CRYPTO-004: Simulator Host Wiring for Real Signal.Interop Crypto"]
    C4A["CRYPTO-004A: Real-Crypto End-to-End Verification Gate"]
    S12["SIM-012: Simulator Facade, ReadModels & Core Cleanup (Done)"]
    S13["SIM-013: Scenario Harness Real Assertions & Strict 1:1 Routing"]
    S13A["SIM-013A: Upstream Profile-Capability Broadcast Workflow (Scenario 05)"]
    S14["SIM-014: Swarm File Transfer Wiring & Scenario 08"]
    S15["SIM-015: Downstream Harness Repair & Full-Solution Gate"]
    S15A["SIM-015A: Final End-to-End Fidelity, Zero-Peeking & Hygiene Gate"]

    C1 --> C1A --> C2 --> C2A --> C3 --> C3A --> C3B --> I1 --> I1A --> C4 --> C4A --> S12 --> S13 --> S13A --> S14 --> S15 --> S15A
```

---

### Ticket `CRYPTO-001` - Real `libsignal` Group V2 & Sender Keys: `Percolator.Domain` & Unit Tests

- **Scope**: Replace placeholder `ZKP\x02` / `AuthCredentialMacBytes` / `ZkProofClass` domain types with authentic Signal Groups V2 (`zkgroup`) value objects, ports, and `UuidCiphertextBytes`-based zero-knowledge role enforcement on `RelayGroupLedger`.
- **Dependencies**: Vendored `source/vendor/Signal.Interop` updated (done).
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Domain`, `Percolator.Domain.Tests` **ONLY**. Downstream projects (`Application`, `Apps.Chat`, `Infrastructure`, `Simulator`, `Desktop*`) are **expected** to fail compilation until `CRYPTO-002`–`CRYPTO-004`.

#### 1. Concrete Domain Contracts (Zero Primitive Obsession, Zero Orphaned Crypto)
1. **New `[ByteArray]` Value Objects (`Percolator.Domain/Security/ValueObjects/`)**:
   - `ServerSecretParamsBytes` (Relay persisted `ServerSecretParams`)
   - `ServerPublicParamsBytes` (Relay public params shared with clients)
   - `AuthCredentialBytes` (Client persisted `AuthCredentialWithPni`)
   - `AuthCredentialResponseBytes` (Wire response from Relay → Client)
   - `UuidCiphertextBytes` (65-byte deterministic `UuidCiphertext` matching `SignalCrypto.UuidCiphertextLength`)
   - `SenderKeyRecordBytes` (serialized native `libsignal` `SenderKeyRecord` for SQLite storage)
   - `SenderKeyDistributionMessageBytes` (serialized native `libsignal` `SenderKeyDistributionMessage`)
   - `SenderKeyMessageBytes` (serialized native `libsignal` `SenderKeyMessage`)
2. **Delete All Non-Signal Placeholder & Hand-Rolled Crypto Types**:
   - Delete `Percolator.Domain/Security/ValueObjects/AuthCredentialMacBytes.cs` and `ZkProofClass.cs`.
   - Delete hand-rolled C# Sender Key models: `Percolator.Domain/Security/Model/GroupSenderKeyRatchet.cs` and `GroupReceiverSession.cs` (replaced by native `libsignal` `GroupCipher` via `Signal.Interop`), plus their unit tests in `Percolator.Domain.Tests`.
3. **Update `GroupCredentials` (`Percolator.Domain/Security/Model/GroupCredentials.cs`)**:
   - Remove `AuthCredentialMac` (`AuthCredentialMacBytes`). Keep `GroupMasterKey`, `ZkGroupPublicParams`, and `BlobKey` (derived from `GroupMasterKey` via `Signal.Interop`).
4. **Update `IZkGroupCryptoOperations` (`Percolator.Domain/Security/Ports/IZkGroupCryptoOperations.cs`)**:
   - Remove `DeriveAuthCredentialMac`.
   - Keep `GenerateGroupMaterial()`, `DerivePublicParams(GroupMasterKey)`, `DeriveBlobKey(GroupMasterKey)`.
   - Add:
     ```csharp
     UuidCiphertextBytes EncryptAci(GroupMasterKey masterKey, PublicIdentityId aci);
     DomainResult<PublicIdentityId> DecryptAci(GroupMasterKey masterKey, UuidCiphertextBytes ciphertext);
     ```
5. **Update `IZkProofEngine` (`Percolator.Domain/Security/Ports/IZkProofEngine.cs`)**:
   - Replace `GenerateGroupPresentation` with:
     ```csharp
     DomainResult<AuthCredentialBytes> ReceiveAuthCredential(
         AuthCredentialResponseBytes response,
         PublicIdentityId aci,
         ulong redemptionTimeEpochSeconds,
         ServerPublicParamsBytes serverPublicParams);

     ZkPresentationBytes PresentAuthCredential(
         AuthCredentialBytes credential,
         ServerPublicParamsBytes serverPublicParams,
         GroupMasterKey groupMasterKey);
     ```
   - **PNI Convention (Zero Ambiguity)**: Percolator does not use phone numbers; pass `aci.ToByteArray()` for both `aciBytes16` and `pniBytes16` consistently in both Relay `IssueAuthCredentialWithPni` and Client `ReceiveAuthCredentialWithPni`.
6. **Update `IZkGroupVerifier` (`Percolator.Domain/Delivery/Ports/IZkGroupVerifier.cs`)**:
   - Verify real `AuthCredentialWithPniPresentation` (no transcript-challenge binding; tries today's UTC midnight `(utcNowSec / 86400) * 86400` and falls back to yesterday's UTC midnight `todayMidnight - 86400`) and return the verified presenter's `UuidCiphertextBytes`:
     ```csharp
     DomainResult<UuidCiphertextBytes> VerifyPresentation(
         ZkPresentationBytes presentation,
         ServerSecretParamsBytes serverSecretParams,
         ZkGroupPublicParams groupPublicParams,
         DateTimeOffset utcNow);
     ```
7. **Update `RelayGroupLedger` (`Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs`)**:
   - Drop transcript-challenge computation and proof-digest replay tracking (mutations are replay-protected by monotonic `ExpectedRevision == CurrentEpoch`; group messages by Sender Key counters).
   - Store encrypted-UUID role sets (`AdminUuidCiphertexts`, `ActiveUuidCiphertexts`, `PendingUuidCiphertexts` — all `IReadOnlySet<UuidCiphertextBytes>`, zero plaintext identities) alongside `EncryptedRosterBlob` and `PublicParams`.
   - **`CreateGenesis`**: Verify `creatorPresentation` via `zkVerifier.VerifyPresentation(..., timeProvider.UtcNow)` and enforce `adminUuidCiphertexts.Contains(creatorAciCiphertext)` and `activeUuidCiphertexts.Contains(creatorAciCiphertext)`.
   - **`CommitMutation`**: Call `zkVerifier.VerifyPresentation(..., timeProvider.UtcNow)` → verified `presenterAciCiphertext`:
     - **`PromotePending`**: Require `PendingUuidCiphertexts.Contains(presenterAciCiphertext)`; the **ledger itself** moves `presenterAciCiphertext` from `PendingUuidCiphertexts` → `ActiveUuidCiphertexts` (leaving `AdminUuidCiphertexts` and all other entries untouched so a pending invitee cannot elevate themselves to `Admin`).
     - **`DeletePending`**: Require `PendingUuidCiphertexts.Contains(presenterAciCiphertext)`; the **ledger itself** removes `presenterAciCiphertext` from `PendingUuidCiphertexts` (leaving `Admin` and `Active` untouched).
     - **Admin mutations (`AddPending`, `DeleteMember`, `ModifyTitle`)**: Require `AdminUuidCiphertexts.Contains(presenterAciCiphertext)`; accept admin-supplied `Admin`/`Active`/`Pending` `UuidCiphertextBytes` sets enforcing `newAdminUuidCiphertexts.Count >= 1`.
     - Atomically replace `EncryptedRosterBlob` and role sets, and increment `CurrentEpoch`.
   - `VerifyReadAccess` / `VerifyDispatchAccess` verifies `presenterAciCiphertext` is in `ActiveUuidCiphertexts` (or `PendingUuidCiphertexts` for read).
8. **Minimal, High-Value Tests (`Percolator.Domain.Tests`)**:
   - Update `RelayGroupLedgerTests.cs` to verify `Admin` vs `PendingMember` vs unauthorized `UuidCiphertextBytes` authorization. Do **not** add boilerplate `[ByteArray]` tests.

#### 2. Acceptance Criteria
- [ ] `Percolator.Domain` and `Percolator.Domain.Tests` compile and pass 100%.

---

### Ticket `CRYPTO-001A` - Domain Crypto Self-Audit Gate

- **Scope**: Mandatory AI self-audit before `CRYPTO-002`.
- **Dependencies**: `CRYPTO-001`.
- **Self-Audit Checklist**:
  1. `git grep -n "AuthCredentialMacBytes\|ZkProofClass\|GroupSenderKeyRatchet\|GroupReceiverSession" -- source/Percolator.Domain/` returns **0 matches**.
  2. Zero naked `byte[]` or `Guid` on `IZkGroupCryptoOperations`, `IZkProofEngine`, `IZkGroupVerifier`, or `RelayGroupLedger`.
  3. `git status` shows edits ONLY in `Percolator.Domain` and `Percolator.Domain.Tests`, and zero 0-byte or stray files.

---

### Ticket `CRYPTO-002` - Real `libsignal` Group V2 & Sender Keys: `Percolator.Application`, `Percolator.Apps.Chat` & Unit Tests

- **Scope**: Wire real KVAC `AuthCredentialWithPni` acquisition/presentation, `UuidCiphertextBytes` role sets, and real `libsignal` `GroupCipher` ports into `Percolator.Application` and `Percolator.Apps.Chat`.
- **Dependencies**: `CRYPTO-001A`.
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Application`, `Percolator.Application.Tests`, `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests` **ONLY**. Do **NOT** modify `Percolator.Domain`, `Percolator.Infrastructure*`, `Percolator.Simulator*`, or `Percolator.Desktop*`.

#### 1. Concrete Application & Chat Contracts
1. **New Driven Ports (`Percolator.Application/Ports/`)**:
   - **`IRelayAuthCredentialClient.cs`**:
     ```csharp
     public sealed record AuthCredentialIssuanceResult(ServerPublicParamsBytes ServerPublicParams, AuthCredentialResponseBytes Response);
     public interface IRelayAuthCredentialClient
     {
         Task<DomainResult<AuthCredentialIssuanceResult>> IssueAuthCredentialAsync(
             RelayEndpoint endpoint,
             PublicIdentityId ownerIdentityId,
             ulong redemptionTimeEpochSeconds,
             CancellationToken ct = default);
     }
     ```
   - **`IAuthCredentialStore.cs`** (keyed by `RelayEndpoint` to match `IRelayAuthCredentialClient` and `GroupChannel.RelayEndpoint`):
     ```csharp
     public sealed record CachedAuthCredential(ServerPublicParamsBytes ServerPublicParams, AuthCredentialBytes Credential, ulong RedemptionTimeEpochSeconds);
     public interface IAuthCredentialStore
     {
         Task<CachedAuthCredential?> GetAsync(RelayEndpoint endpoint, PublicIdentityId ownerIdentityId, ulong redemptionTimeEpochSeconds, CancellationToken ct = default);
         Task SaveAsync(RelayEndpoint endpoint, PublicIdentityId ownerIdentityId, CachedAuthCredential credential, CancellationToken ct = default);
     }
     ```
   - **`ISignalGroupCipher.cs`** (wraps `Signal.Interop`'s native `libsignal` `GroupCipher` / `SenderKey` engine; zero naked `byte[]`):
     ```csharp
     public sealed record CreatedSenderKeyDistribution(SenderKeyChainId ChainId, SenderKeyDistributionMessageBytes Message);
     public interface ISignalGroupCipher
     {
         Task<DomainResult<CreatedSenderKeyDistribution>> CreateDistributionMessageAsync(ChannelId channelId, PublicIdentityId senderId, DeviceId senderDeviceId, CancellationToken ct = default);
         Task<DomainResult> ProcessDistributionMessageAsync(ChannelId channelId, PublicIdentityId senderId, DeviceId senderDeviceId, SenderKeyDistributionMessageBytes distributionMessage, CancellationToken ct = default);
         Task<DomainResult<SenderKeyMessageBytes>> EncryptGroupMessageAsync(ChannelId channelId, PublicIdentityId senderId, DeviceId senderDeviceId, ReadOnlyMemory<byte> plaintext, CancellationToken ct = default);
         Task<DomainResult<byte[]>> DecryptGroupMessageAsync(ChannelId channelId, PublicIdentityId senderId, DeviceId senderDeviceId, SenderKeyMessageBytes ciphertext, CancellationToken ct = default);
         Task InvalidateSenderKeyAsync(ChannelId channelId, PublicIdentityId senderId, DeviceId senderDeviceId, CancellationToken ct = default);
     }
     ```
   - **`ISenderKeyRecordStore.cs`** (replaces deleted `IGroupSenderKeyRepository.cs` and `IGroupReceiverSessionRepository.cs` — delete both old interfaces and their in-memory test doubles; intentionally uses `ChannelId` as the `libsignal` `distribution_id`):
     ```csharp
     public interface ISenderKeyRecordStore
     {
         Task<SenderKeyRecordBytes?> LoadAsync(ChannelId distributionId, PublicIdentityId senderId, DeviceId senderDeviceId, CancellationToken ct = default);
         Task StoreAsync(ChannelId distributionId, PublicIdentityId senderId, DeviceId senderDeviceId, SenderKeyRecordBytes record, CancellationToken ct = default);
         Task DeleteAsync(ChannelId distributionId, PublicIdentityId senderId, DeviceId senderDeviceId, CancellationToken ct = default);
     }
     ```
2. **Update `IAnonymousGroupRelayClient` (`Percolator.Application/Ports/IAnonymousGroupRelayClient.cs`)**:
   - Add `IReadOnlyList<UuidCiphertextBytes> AdminUuidCiphertexts`, `ActiveUuidCiphertexts`, `PendingUuidCiphertexts` to `CreateGroupRelayRequest` and `ApplyGroupChangeRelayRequest` (computed via `IZkGroupCryptoOperations.EncryptAci`).
3. **Update `GroupLifecycleService` (`Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs`)**:
   - Acquire/cache UTC-midnight `AuthCredentialBytes` via `IAuthCredentialStore` + `IRelayAuthCredentialClient` (receiving/verifying via `IZkProofEngine.ReceiveAuthCredential`). Require pre-existing relay linkage (fail with `RELAY_NOT_LINKED` if the persona is not linked to the group's relay—do **not** auto-provision mailboxes).
   - Generate real ZK presentations via `IZkProofEngine.PresentAuthCredential(...)`.
   - Compute encrypted-UUID role lists via `IZkGroupCryptoOperations.EncryptAci(...)` on genesis and mutations.
4. **Wire `ISignalGroupCipher` into `GroupKeyDistributionService`, `OutboundEgressPipeline`, and `InboundIngressPipeline`**:
   - Replace hand-rolled C# `GroupSenderKeyRatchet` / `GroupReceiverSession` encryption/decryption calls with `ISignalGroupCipher` while preserving lazy SKDM distribution (`ISenderKeyDistributionRepository`) and consent-gated inbound SKDM checks.
   - Because `ISignalGroupCipher.EncryptGroupMessageAsync` produces a complete, signed native `libsignal` `SenderKeyMessageBytes`, `OutboundEgressPipeline` packs `SenderKeyMessageBytes` as an opaque group payload (no manual ratchet-header/signature packing) and `InboundIngressPipeline` passes it directly to `ISignalGroupCipher.DecryptGroupMessageAsync`.

#### 2. Acceptance Criteria
- [ ] `Percolator.Application`, `Percolator.Application.Tests`, `Percolator.Apps.Chat`, and `Percolator.Apps.Chat.Tests` compile and pass 100%.

---

### Ticket `CRYPTO-002A` - Application & Apps.Chat Crypto Self-Audit Gate

- **Scope**: Mandatory AI self-audit before `CRYPTO-003`.
- **Dependencies**: `CRYPTO-002`.
- **Self-Audit Checklist**:
  1. `git grep -n "AuthCredentialMac\|ZkProofClass\|Lazy<\|Google\.Protobuf" -- source/Percolator.Application/ source/Percolator.Apps.Chat/` returns **0 matches**.
  2. `git status` shows edits ONLY in `Percolator.Application*` and `Percolator.Apps.Chat*`, and zero 0-byte or stray files.

---

### Ticket `CRYPTO-003` - Real `libsignal` `Signal.Interop` Wiring: `Percolator.Infrastructure` & Unit Tests

- **Scope**: Replace all fake `ZKP\x02` / HKDF placeholders and hand-rolled C# Sender Key crypto with real `Signal.Interop` (`libsignal`) native implementations, add authenticated Relay `IssueAuthCredential` gRPC RPC + SQLite persistence, and audit `SignalCryptoEngine`.
- **Dependencies**: `CRYPTO-002A`.
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Domain.IntegrationTests` **ONLY**. Do **NOT** modify `Percolator.Simulator*` or `Percolator.Desktop*`.
- **Schema & Compatibility Note**: Pre-release hard break (schema + wire). **No EF migrations, no data migration, and no table-wiping logic**—update EF Core entities and `PercolatorDbContext.OnModelCreating` cleanly (local SQLite DB files are deleted manually before execution).

#### 1. Concrete Infrastructure Implementations
1. **Rewrite `ZkgroupCryptographyService` (`Percolator.Infrastructure/Security/ZkgroupCryptographyService.cs`)**:
   - **Delete `ZKP\x02` (`PresentationMagic`) and HKDF `DeriveAuthCredentialMac` completely.**
   - Implement `IZkGroupCryptoOperations`, `IZkProofEngine`, and `IZkGroupVerifier` strictly using `Signal.Interop.SignalCrypto` (disposing all `SafeHandle`s via `using`):
     - `GenerateGroupMaterial`, `DerivePublicParams`, `DeriveBlobKey` → `GenerateGroupSecretParams`, `DeriveGroupSecretParams`, `GetGroupMasterKey`, `GetGroupPublicParams`, `GetBlobKey`.
     - `EncryptAci`, `DecryptAci` → `SignalCrypto.EncryptAci`, `SignalCrypto.DecryptAci`.
     - `PresentAuthCredential` → `DeserializeAuthCredentialWithPni` + `DeserializeServerPublicParams` + `DeriveGroupSecretParams` → `SignalCrypto.PresentAuthCredentialWithPni` → `SerializeAuthCredentialWithPniPresentation`.
     - `VerifyPresentation` → `DeserializeAuthCredentialWithPniPresentation` + `DeserializeServerSecretParams` + `DeserializeGroupPublicParams` → `SignalCrypto.VerifyAuthCredentialWithPniPresentation` → `SignalCrypto.GetAciCiphertext` → return `UuidCiphertextBytes.FromSpan(...)`.
     - Expose Relay server helpers: `GenerateServerSecretParams`, `GetServerPublicParams`, `IssueAuthCredentialWithPni`, `ReceiveAuthCredentialWithPni`.
2. **Implement `SignalInteropGroupCipher : ISignalGroupCipher` & `SqliteSenderKeyRecordStore : ISenderKeyRecordStore`**:
   - Delete obsolete `SqliteGroupSenderKeyRepository.cs`, `SqliteGroupReceiverSessionRepository.cs`, and their old entities/DbSets (replaced by `SqliteSenderKeyRecordStore` storing `SenderKeyRecordBytes` blobs).
   - Implement `SignalInteropGroupCipher` (`Percolator.Infrastructure/Security/SignalInteropGroupCipher.cs`, new) with pinned `SenderKeyStoreVTable` (freeing all `GCHandle`s on `Dispose`) backed by `ISenderKeyRecordStore`.
   - Delegate to `SignalCrypto.CreateSenderKeyDistributionMessage`, `ProcessSenderKeyDistributionMessage`, `EncryptGroupMessage`, `DecryptGroupMessage`, `SerializeSenderKeyRecord`, `DeserializeSenderKeyRecord`, and `GetKeyId`.
   - **Note on `ChainId` extraction**: `SignalCrypto.GetKeyId` operates on `SenderKeyMessageSafeHandle` (not `SenderKeyDistributionMessageSafeHandle`). In `CreateDistributionMessageAsync`, extract the 31-bit `SenderKeyChainId` from `SenderKeyDistributionMessage` wire bytes (1-byte version prefix + Protobuf field 1 `uint32 id`), and align `redemptionTimeEpochSeconds` to UTC midnight (`(ulong)(utcNowUnixSec / 86400) * 86400`) as required by `libsignal` `zkgroup`.
3. **Relay `ServerSecretParams` Persistence & Authenticated `IssueAuthCredential` RPC**:
   - Persist Relay's `ServerSecretParamsBytes` in SQLite (generated once per Relay via `SignalCrypto.GenerateServerSecretParams` + `SerializeServerSecretParams`).
   - Add `rpc IssueAuthCredential(IssueAuthCredentialRequest) returns (IssueAuthCredentialResponse);` unconditionally to `Percolator.Infrastructure/Protos/authenticated_relay.proto`, returning `server_public_params` + `auth_credential_response` (`SerializeAuthCredentialWithPniResponse`).
   - **Tenancy + ACI Proof-of-Possession (Zero Mailbox-to-Identity Persistence)**: Gate `IssueAuthCredential` with **both** (1) a valid mailbox drain token (proves relay tenancy / anti-spam without persisting any mailbox-to-identity link) **and** (2) an Ed25519 signature by `GrpcRelayAuthCredentialClient` over `("Percolator.IssueAuthCredential" || ownerIdentityId || redemptionTimeEpochSeconds)` using `IdentityPrivateKey` (from `ILocalIdentityKeyStore`), verified by the Relay against `ownerIdentityId`'s already-hosted `IdentityKey` (reject unknown ACIs).
   - Implement `GrpcRelayAuthCredentialClient : IRelayAuthCredentialClient` and `SqliteAuthCredentialStore : IAuthCredentialStore`.
   - Update `anonymous_group.proto`, `AnonymousGroupRelayEndpoint`, `GrpcAnonymousGroupRelayClient`, `SqliteRelayLedgerRepository`, and **`TransportDispatcher.cs`** (group dispatch path must obtain cached `AuthCredentialBytes` via `IAuthCredentialStore`/`IRelayAuthCredentialClient` and call `IZkProofEngine.PresentAuthCredential(...)`, deleting its old `creds.AuthCredentialMac` lookup) to transmit, persist, and enforce `AdminUuidCiphertexts` / `ActiveUuidCiphertexts` / `PendingUuidCiphertexts`.
4. **Audit `SignalCryptoEngine.cs` (Document-and-Defer)**:
   - Audit `SignalCryptoEngine.cs` and document any 1:1 X25519/PQXDH findings in the completion summary—do **not** add NSec/BouncyCastle or implement Kyber/PQXDH inside `CRYPTO-003`.
5. **DI Registration & Minimal High-Value Tests**:
   - Register `ZkgroupCryptographyService`, `SignalInteropGroupCipher`, `GrpcRelayAuthCredentialClient`, `SqliteAuthCredentialStore` in `InfrastructureServiceCollectionExtensions.cs`.
   - Test real native `Signal.Interop` round-trips in `ZkgroupCryptographyServiceTests.cs`, `SignalInteropGroupCipherTests.cs`, and `AnonymousGroupRelayEndpointTests.cs`. Delete obsolete `GroupSessionScenarioTests.cs` in `Percolator.Domain.IntegrationTests` and update `GroupMutationScenarioTests.cs` / `ScenarioZkProofEngine.cs`.

#### 2. Acceptance Criteria
- [ ] `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, and `Percolator.Domain.IntegrationTests` compile and pass 100%.

---

### Ticket `CRYPTO-003A` - Replace Hand-Rolled `BigInteger` X25519 in `SignalCryptoEngine`

- **Scope**: Delete the non-constant-time `BigInteger` Montgomery ladder (`Curve25519Core`) from `Percolator.Infrastructure/Security/SignalCryptoEngine.cs` and delegate `GenerateEphemeralKeyPair` and `ComputeDiffieHellman` to `Signal.Interop`'s native constant-time `SignalCrypto.GenerateX25519KeyPair` and `SignalCrypto.X25519CalculateAgreement`.
- **Dependencies**: `CRYPTO-003` (and updated vendored `source/vendor/Signal.Interop` with X25519 exports — already copied).
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests` **ONLY**. Do **NOT** modify `Percolator.Domain*`, `Percolator.Application*`, `Percolator.Apps.*`, `Percolator.Simulator*`, or `Percolator.Desktop*`.

#### 1. Concrete Changes
> **Interop Hint**: Read `source/vendor/Signal.Interop/readme.md` for all `Signal.Interop` C# API signatures and buffer sizes—do **not** use reflection or guess signatures.

1. **`Percolator.Infrastructure/Security/SignalCryptoEngine.cs`**:
   - Delete `internal static class Curve25519Core` and `using System.Numerics;`.
   - Use these exact `Signal.Interop.SignalCrypto` signatures:
     ```csharp
     SignalCrypto.X25519KeyLength // 32
     SignalCrypto.GenerateX25519KeyPair(Span<byte> outPrivateKey32, Span<byte> outPublicKey32)
     SignalCrypto.X25519CalculateAgreement(ReadOnlySpan<byte> privateKey32, ReadOnlySpan<byte> publicKey32, Span<byte> outSharedSecret32)
     ```
   - In `GenerateEphemeralKeyPair()`: call `SignalCrypto.GenerateX25519KeyPair(privBytes, pubBytes)` (zeroizing `privBytes` after `EphemeralPrivateKey.FromSpan`).
   - In `ComputeDiffieHellman(privateKey, publicKey)`: call `SignalCrypto.X25519CalculateAgreement(privateKey, publicKey, secret)` (zeroizing `secret` after `SharedSecret.FromSpan`).
2. **Verify**: Run `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj` and `dotnet test source/Percolator.Domain.IntegrationTests/Percolator.Domain.IntegrationTests.csproj` — 100% pass.

#### 2. Acceptance Criteria
- [ ] `Curve25519Core` and `BigInteger` are completely deleted from `SignalCryptoEngine.cs`.
- [ ] `Percolator.Infrastructure.Tests` and `Percolator.Domain.IntegrationTests` pass 100%.

---

### Ticket `CRYPTO-003B` - Infrastructure Real-Crypto Self-Audit Gate

- **Scope**: Mandatory AI self-audit covering both `CRYPTO-003` and `CRYPTO-003A` before starting `CRYPTO-004`.
- **Dependencies**: `CRYPTO-003A`.
- **Self-Audit Checklist**:
  1. `git grep -n "PresentationMagic\|ZKP\\\\x02\|AuthCredentialMacInfo\|DeriveAuthCredentialMac\|Curve25519Core\|BigInteger" -- source/Percolator.Infrastructure/Security/` returns **0 matches**.
  2. Confirm `SignalInteropGroupCipher` pins `GCHandle` delegates and frees them in `Dispose()` (no GC access violations).
  3. Confirm zero edits to `Percolator.Simulator*` or `Percolator.Desktop*`, and `git status` has zero 0-byte or stray files.

---

### Ticket `INFRA-001` - Standardize All 19 SQLite Repositories to `IDbContextFactory` (`repository.spec.md`)

- **Scope**: Eliminate SQLite deadlocks and captive/concurrent `DbContext` access across `Percolator.Infrastructure` by migrating all 19 remaining `PercolatorDbContext`-injecting repositories/query services (including the 2 dual-constructor relay repos) to `IDbContextFactory<PercolatorDbContext>` per `Percolator.Infrastructure/spec/repository.spec.md` (`[REPO-001]`, `[REPO-003]`, `[REPO-009]`), registering them as `Singleton` in DI, and verifying WAL + `busy_timeout`.
- **Dependencies**: `CRYPTO-003B`.
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests` **ONLY**. Do **NOT** modify `Percolator.Domain*`, `Percolator.Application*`, `Percolator.Apps.*`, `Percolator.Simulator*`, `Percolator.ApplicationIntegrationTests`, or `Percolator.Desktop*`.

#### 1. All 19 Repositories / Query Services to Migrate (`Percolator.Infrastructure/Persistence/Repositories/`)
Replace `PercolatorDbContext _dbContext` / `PercolatorDbContext? _dbContext` (and remove `[ActivatorUtilitiesConstructor]` raw-context constructors) with `IDbContextFactory<PercolatorDbContext> _dbContextFactory`, open `await using var db = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);` per method, use `.AsNoTracking()` on read queries, and add the `repository.spec.md` governance header:
1. `SqlChatMessageRepository.cs`
2. `SqlGroupInvitationQueryService.cs`
3. `SqlGroupInvitationRepository.cs`
4. `SqlOutboxQueryService.cs`
5. `SqlPeerIntroductionConsentRepository.cs`
6. `SqlUnknownGroupMessageCacheRepository.cs`
7. `SqliteAuthCredentialStore.cs`
8. `SqliteChannelRepository.cs`
9. `SqliteGroupCredentialsRepository.cs`
10. `SqliteOutboxRepository.cs`
11. `SqlitePeerContactRepository.cs`
12. `SqlitePeerMailboxRoutingRepository.cs`
13. `SqlitePeerProfileRepository.cs`
14. `SqlitePendingHandshakeRepository.cs`
15. `SqlitePendingIngressStore.cs`
16. `SqliteRatchetSessionRepository.cs`
17. `SqliteSenderKeyDistributionRepository.cs`
18. `SqliteRelayProfileRepository.cs` (remove raw `PercolatorDbContext?` constructor/field)
19. `SqliteRelayLedgerRepository.cs` (remove raw `PercolatorDbContext?` constructor/field)

#### 2. DI Registration & SQLite Concurrency (`Percolator.Infrastructure/`)
- **`InfrastructureServiceCollectionExtensions.cs`**: Change all 19 registrations from `AddScoped` to **`AddSingleton`** (per `[REPO-001]`).
- **SQLite Concurrency**: Verify SQLite connection setup configures `PRAGMA journal_mode=WAL;` and `PRAGMA busy_timeout=5000;` so concurrent short-lived writers wait cleanly instead of failing with `SQLITE_BUSY`.

#### 3. Unit Tests to Update (`Percolator.Infrastructure.Tests/` — 17 Files)
Update constructor calls in these 17 test files to pass `IDbContextFactory<PercolatorDbContext>` instead of a raw `PercolatorDbContext` (do **not** add new boilerplate tests):
1. `Persistence/Contacts/SqlPeerContactQueryServiceTests.cs`
2. `Persistence/Contacts/SqliteChannelRepositoryTests.cs`
3. `Persistence/Contacts/SqlitePeerContactRepositoryTests.cs`
4. `Persistence/Outbox/SqlOutboxQueryServiceTests.cs`
5. `Persistence/Outbox/SqliteOutboxRepositoryTests.cs`
6. `Persistence/Relay/SqlitePeerMailboxRoutingRepositoryTests.cs`
7. `Persistence/Relay/SqliteRelayLedgerRepositoryTests.cs`
8. `Persistence/Relay/SqliteRelayProfileRepositoryTests.cs`
9. `Persistence/Repositories/SqlitePeerIntroductionConsentRepositoryTests.cs`
10. `Persistence/SqlitePendingIngressStoreTests.cs`
11. `Persistence/Vault/SqliteGroupCredentialsRepositoryTests.cs`
12. `Persistence/Vault/SqliteRatchetSessionRepositoryTests.cs`
13. `Plugins/Chat/DisappearingMessageEvictionWorkerTests.cs`
14. `Plugins/Chat/SqlChatMessageQueryServiceTests.cs`
15. `Plugins/Chat/SqlChatMessageRepositoryTests.cs`
16. `Plugins/Chat/SqlConversationListQueryServiceTests.cs`
17. `Plugins/Chat/SqlUnknownGroupMessageCacheRepositoryTests.cs`

#### 4. Acceptance Criteria
- [ ] `Percolator.Infrastructure` and `Percolator.Infrastructure.Tests` compile and pass 100%.

---

### Ticket `INFRA-001A` - Repository Spec & Deadlock Self-Audit Gate

- **Scope**: Mandatory AI self-audit before `CRYPTO-004`.
- **Dependencies**: `INFRA-001`.
- **Self-Audit Checklist**:
  1. `git grep -n "private readonly PercolatorDbContext" -- source/Percolator.Infrastructure/Persistence/Repositories/` returns **0 matches** (catches both nullable and non-nullable fields).
  2. Confirm all 19 migrated repositories are registered as `AddSingleton` in `InfrastructureServiceCollectionExtensions.cs`.
  3. Confirm zero edits outside `Percolator.Infrastructure*` and `git status` has zero 0-byte or stray files.

---

### Ticket `CRYPTO-004` - Simulator Host Wiring for Real `Signal.Interop` Crypto

- **Scope**: Wire the real `Signal.Interop` Relay and Persona crypto services into `SimulatedRelayHost` and `SimulatedPersonaHost`, and verify Scenario `06-group-chat-and-epochs.json` passes end-to-end over real localhost TLS 1.3 gRPC.
- **Dependencies**: `INFRA-001A`.
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Simulator`, `Percolator.Simulator.Tests` **ONLY**, plus the user-approved narrow serializer fix limited to `Percolator.Infrastructure/Protos/chat.proto`, `Percolator.Infrastructure/Serialization/ProtobufPayloadSerializer.cs`, and `Percolator.Infrastructure.Tests/Plugins/Chat/ProtobufChatSerializerTests.cs`, plus the user-approved pairwise-lock fix limited to `Percolator.Application/Egress/PairwisePayloadSender.cs` and focused regression coverage in `Percolator.Application.Tests`, plus the user-approved mutation-actor credential epoch fix limited to `Percolator.Apps.Chat/Features/Groups/GroupLifecycleService.cs` and `Percolator.Apps.Chat.Tests/Features/Groups/GroupLifecycleServiceTests.cs`.

#### 1. Concrete Changes
> **No Direct `Signal.Interop` Calls Needed**: `CRYPTO-004` does **not** call `Signal.Interop` directly—only wire the already-implemented `Percolator.Infrastructure` classes (`RelayServerSecretParamsProvider`, `RelayAciIdentityKeyPinStore`, `ZkgroupCryptographyService`, `SignalInteropGroupCipher`, `GrpcRelayAuthCredentialClient`, `SqliteAuthCredentialStore`). Do **not** inspect `Signal.Interop.dll`.

1. **`SimulatedRelayHost.cs`**: Wire `RelayServerSecretParamsProvider`, `RelayAciIdentityKeyPinStore`, and `ZkgroupCryptographyService` into `AnonymousGroupRelayEndpoint` and `AuthenticatedRelayEndpoint` (which exposes `IssueAuthCredential`).
2. **`SimulatedPersonaHost.cs`**: Ensure `IZkGroupCryptoOperations`, `IZkProofEngine`, `IRelayAuthCredentialClient`, `IAuthCredentialStore`, `ISenderKeyRecordStore`, and `ISignalGroupCipher` are wired via `InfrastructureServiceCollectionExtensions`.
3. **Group Invitation Self-Promotion Wire Fields**: Add `group_master_key = 8`, `group_public_params = 9`, and `revision = 10` to `GroupInvitationProto` and round-trip `GroupMasterKey`, `ZkGroupPublicParams`, and `Revision` in `ProtobufPayloadSerializer`; cover this in `ProtobufChatSerializerTests`. This was discovered because Scenario `06` invitations otherwise arrive without self-promotion key material.
4. **Group Change Fan-Out Wire Registration**: Scenario `06` next exposed that `GroupChangeDto` was not registered in `ProtobufPayloadSerializer`; with user approval, add `GroupChangeNotificationProto` (`channel_id = 1`, `signed_group_change = 2`) to `chat.proto`, register/round-trip `GroupChangeDto` in `ProtobufPayloadSerializer`, and cover it in `ProtobufChatSerializerTests`.
5. **First Group Message Keyed-Lock Deadlock**: Scenario `06` now reaches the first group message and freezes because `OutboundEgressPipeline` holds the group channel lock while lazy sender-key distribution sends pairwise SKDMs through `PairwisePayloadSender`, which attempts to acquire the same non-reentrant keyed channel lock. With user approval, fix `PairwisePayloadSender` to lock the pairwise ratchet session using `ChannelId.DeterministicForDirect(context.SenderIdentityId, context.RecipientIdentityId.Value)` instead of the transport correlation channel, and add focused regression coverage in `Percolator.Application.Tests`.
6. **Scenario Epoch Assertion Correction**: Update Scenario `06` `ExpectedEpoch` from stale pre-Group-V2 `1` to `3`: genesis `0`, Bob promotion `1`, Charlie promotion `2`, Charlie eviction `3`. If Bob remains at epoch `2` after this correction, diagnose whether Alice's epoch-3 eviction `GroupChangeDto` was not received/applied over the 1:1 fan-out path.
7. **Epoch-3 Convergence Assertion Semantics**: After correcting `ExpectedEpoch` to `3`, Scenario `06` reports relay epoch `3` with Charlie still at epoch `2`. This is expected for the evicted member: eviction fan-out goes only to remaining active members, and the relay rejects Charlie's later fetches after removing Charlie's encrypted UUID. Track successful `(groupName, memberAlias)` evictions in `ScenarioContext` during `EvictGroupMemberStep` and skip those evicted personas in `AssertGroupEpochAssertion`; only non-evicted active members can converge to post-eviction epochs. Keep the assertion diagnostic alias output added during triage.
8. **Mutation-Actor Credential Epoch Root Cause**: With evicted Charlie correctly excluded, Scenario `06` identifies Alice as the active member still at epoch `2`. This is a core `GroupLifecycleService` defect: after Alice commits the epoch-3 eviction, the service persists the epoch-3 `GroupChannel` but never advances/persists her `GroupCredentials.CurrentEpoch`. With user approval, advance and persist actor credentials after successful relay commit in `EvictGroupMemberAsync` and `RenameGroupAsync`, with focused coverage in `GroupLifecycleServiceTests`.
9. **Verify**: Run headless `--replay source/Percolator.Simulator/Scenarios/06-group-chat-and-epochs.json` over real localhost TLS 1.3 gRPC.

#### 2. Acceptance Criteria
- [x] `Percolator.Simulator` compiles cleanly and Scenario `06` passes 100% with real `Signal.Interop` `AuthCredentialWithPni` + `UuidCiphertext` + `GroupCipher` crypto. Verified headless `--replay Scenarios/06-group-chat-and-epochs.json`: 21 steps and 8 assertions passed over localhost TLS gRPC.

---

### Ticket `CRYPTO-004A` - Real-Crypto End-to-End Verification Gate

- **Status**: Complete.
- **Scope**: Mandatory AI self-audit before starting `SIM-012`.
- **Dependencies**: `CRYPTO-004`.
- **Self-Audit Checklist**:
  1. Confirm Scenarios `02`, `03`, `06` pass headless `--replay` over real localhost TLS 1.3 gRPC with real `Signal.Interop` crypto. **Passed**: Scenario `02` completed 9 steps and 5 assertions; Scenario `03` completed 10 steps and 3 assertions; Scenario `06` completed 21 steps and 8 assertions.
  2. Confirm zero `FakeZkGroupCryptoOperations` or placeholder crypto in any non-test project. **Passed**: `FakeZk` and placeholder/stub crypto searches in `Percolator.Simulator` and `Percolator.Infrastructure` production C# returned zero matches.
  3. Confirm `git status` has zero 0-byte or stray files. **Passed**: tracked zero-byte audit returned 0; `git status --porcelain` shows only expected modified CRYPTO-004 files and no untracked/stray files.

---

### Ticket `SIM-012` - Simulator Facade, ReadModels & Core Cleanup

- **Status**: Complete (already implemented in the current repository tree; proceed directly to `SIM-013`).
- **Verified Present**:
  - `NodeModels.cs` & `PersonaNodeFacade.cs`: `ConversationSummaryReadModel.RemotePeerId`, `ChatMessageReadModel.IsRead`, `ChatMessageReadModel.IsEdited`, and `MarkConversationReadAsync` are wired.
  - `PersonaNodeFacade.cs` & `PersonaConversationsTabViewModel.cs`: `IntroducePeersAsync` and `RespondToIntroductionConsentAsync` delegate to `IChatService` and handle reactive introduction consent events.
  - `GroupInvitationService.SendInvitationAsync` and manual `new SignalCryptoEngine(...)` calls in `PersonaNodeFacade.cs` are deleted (`0` matches).

---

### Ticket `SIM-013` - Scenario Harness Real Assertions & Strict 1:1 Routing

- **Status**: Complete (commit `a5c6c55c`; Scenarios `02`, `03`, `04`, and `06` pass 100%; Scenario `05` is blocked solely on the missing upstream profile-capability broadcast owned by `SIM-013A`).
- **Scope**: Eliminate all non-file-transfer stubbed assertions (`// Passed` and log-only assertions), the `MarkConversationReadStep` no-op, and the blind `ResolveDirectChannelIdAsync` / `ChannelId.DeterministicForDirect` cheat in `ScenarioRunnerService.cs`.
- **Dependencies**: `SIM-012` (Complete).
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Simulator`, `Percolator.Simulator.Tests` **ONLY**. **Do NOT modify** `Percolator.Domain`, `Percolator.Application`, `Percolator.Apps.*`, `Percolator.Infrastructure`, or `Percolator.Desktop*`.
- **Mandatory Stop-and-Ask Rule**: Enabling real assertions for Scenarios `02`–`06` may expose genuine upstream bugs (just as `CRYPTO-004` exposed Group V2 bugs). If an assertion fails due to a real defect in `Percolator.Application`, `Percolator.Apps.Chat`, or `Percolator.Infrastructure`, or if a negative-test scenario intentionally triggers `LogLevel.Error`, **STOP and ask the user**—do **not** weaken the assertion or add a simulator workaround.

#### 1. Concrete Changes (`SimulatedPersonaHost.cs`, `IPersonaNodeFacade.cs`, `PersonaNodeFacade.cs`, `ScenarioRunnerService.cs`, Scenarios `03`/`04`)
1. **Peer Profile Query on Facade (`SimulatedPersonaHost.cs`, `IPersonaNodeFacade.cs`, `PersonaNodeFacade.cs`)**:
   - Register `services.AddScoped<IPeerProfileQueryService, PeerProfileQueryService>();` in `SimulatedPersonaHost.cs` (using `Percolator.Application.Ports` / `Percolator.Application.Profiles`).
   - Add `Task<string?> GetPeerProfileDisplayNameAsync(PublicIdentityId peerId, CancellationToken ct = default)` delegating to `IPeerProfileQueryService.GetProfileAsync(peerId, ct)` inside the persona's own DI scope (returns `profile?.DisplayName`). This allows `AssertProfileSyncedAssertion` to verify synced profile display names without breaking contact nickname immutability or peeking into another node's DI container.
2. **Scenario-Scoped Hybrid Log & Telemetry Capture (`ScenarioRunnerService.cs`)**:
   - Exact lifecycle: (1) reset topology/network/virtual clock, (2) create `ScenarioContext`, (3) subscribe to `_logSink.LogStream` and `IProtocolTelemetryStateService.EventRecorded` into thread-safe `ConcurrentQueue` buffers, (4) execute steps/assertions, (5) dispose both subscriptions in `finally`.
   - If `_logSink` or `_telemetry` is null when executing a capture-dependent assertion, fail fast with `ScenarioExecutionException` (never silently pass).
3. **Replace All Non-File-Transfer Stubbed & Log-Only Assertions** (**Poll up to 10–12s at 200ms intervals** via facades only for every async convergence assertion; throw `ScenarioAssertionException` on failure):
   - **Channel Selection & Text Matching Rule**: For message assertions that take `(PersonaAlias, text)` (`AssertMessageRead`, `AssertMessageExpired`, `AssertReactionPresent`, `AssertMessageEdited`, `AssertMessageTombstoned`), scan all non-group conversations on `PersonaAlias` using **exact text equality** (no substring fallback). For presence assertions (`Read`, `Reaction`, `Edited`), fail if zero or multiple distinct messages match.
   - `AssertMessageReadAssertion(PersonaAlias, MessageText)`: Poll `GetTranscriptAsync` on `PersonaAlias` (the sender checking for the remote read receipt) until the matching outgoing message has `IsRead == true`. Add a `MarkConversationRead` (`owner=Bob`, `peer=Alice`) + `AssertMessageRead` (`persona=Alice`) pair to `04-rich-chat-and-virtual-clock.json` so read receipts are actively exercised.
   - `AssertZeroErrorsAssertion` (**Hybrid**): Wait a **500ms quiescence window** while continuing capture, then assert zero `IsError == true` entries in captured `ProtocolTelemetryEvent`s **and** zero `entry.Level >= LogLevel.Error` entries in captured `SimulatorLogEntry` items.
   - `AssertLogContainsCodeAssertion` (**Hybrid**): Search across `SimulatorLogEntry` (`Message`, `Category`, `Exception`) and `ProtocolTelemetryEvent` (`StatusText`, `RpcOrEventName`, `RawDetailsJson`). For Scenario `03-prekey-depletion.json`, replace literal `"CORRUPTED"` with recipient-side tamper-detection matching any of the real upstream codes (`PACKER_CORRUPT_WIRE`, `HANDSHAKE_DECRYPT_FAILED`, `DECRYPTION_FAILED`)—do **not** emit a synthetic relay `"CORRUPTED"` log; if Bob only logs a raw exception without one of those codes, stop and report the exact log line.
   - `AssertHostedOpkCountAssertion`: Preserve canonical-pool semantics (`100` target pool size in `PreKeyMaintenanceService`; treat `PublishPreKeysStep.OneTimeKeyCount` as legacy/ignored). Poll `GetHostedPreKeySummariesAsync` and throw `ScenarioAssertionException` if `match == null || match.OneTimePreKeyCount < a.ExpectedCount`.
   - `AssertMailboxQueueDepthAssertion`: Poll `GetMailboxQueuesAsync` until `totalEnvelopes == a.ExpectedDepth`; throw `ScenarioAssertionException` on timeout.
   - `AssertMessageExpiredAssertion`: Poll `GetTranscriptAsync` across non-group conversations on `PersonaAlias` until no message with exact `Text == a.ExpectedText` remains; throw `ScenarioAssertionException` if still present at deadline.
   - `AssertReactionPresentAssertion`: Poll `GetTranscriptAsync` across non-group conversations on `PersonaAlias` until the exact-matching message has `Reactions.ContainsKey(a.ExpectedEmoji)`; fix the inverted conditional and throw `ScenarioAssertionException` on failure.
   - `AssertMessageEditedAssertion`: Poll `GetTranscriptAsync` across non-group conversations on `PersonaAlias` until a message with `IsEdited == true` and exact `Text == a.ExpectedNewText` exists; throw `ScenarioAssertionException` on failure.
   - `AssertMessageTombstonedAssertion`: Poll `GetTranscriptAsync` across non-group conversations on `PersonaAlias` until no message with exact `Text == a.OriginalMessageText` remains (since `SimulatorChatQueryService.GetTranscriptAsync` filters `!m.IsTombstone`); throw `ScenarioAssertionException` on failure.
   - `AssertProfileSyncedAssertion`: Poll `obsPersona.GetPeerProfileDisplayNameAsync(targetPersona.PublicIdentityId, ct)` until it equals `a.ExpectedDisplayName`; throw `ScenarioAssertionException` on failure.
4. **Replace `MarkConversationReadStep` No-Op**:
   - Resolve the direct channel between `OwnerAlias` and `PeerAlias` via `ResolveDirectChannelIdAsync` and delegate to `IPersonaNodeFacade.MarkConversationReadAsync`.
5. **Fix Blind 1:1 Channel Resolution (`ResolveDirectChannelIdAsync`)**:
   - Filter strictly by `c.RemotePeerId == recipient.PublicIdentityId` instead of `convs.FirstOrDefault(c => !c.IsGroup)`.
   - Delete the out-of-band `ChannelId.DeterministicForDirect(...)` fallback and throw `ScenarioExecutionException` if no direct channel exists between the specified pair.

#### 2. Acceptance Criteria
- [x] Zero `DeterministicForDirect`, zero non-file-transfer `// Passed` or log-only assertion stubs, and zero `MarkConversationReadStep` no-ops remain in `ScenarioRunnerService.cs`.
- [x] Run each scenario individually over real localhost TLS 1.3 gRPC (`02`, `03`, `04`, `06` passed; `05` completed by `SIM-013A`; `08` owned by `SIM-014`):
  ```powershell
  dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj -- --replay source/Percolator.Simulator/Scenarios/02-relayed-stealth-and-chat.json
  dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj -- --replay source/Percolator.Simulator/Scenarios/03-prekey-depletion.json
  dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj -- --replay source/Percolator.Simulator/Scenarios/04-rich-chat-and-virtual-clock.json
  dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj -- --replay source/Percolator.Simulator/Scenarios/05-advanced-chat-and-profiles.json
  dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj -- --replay source/Percolator.Simulator/Scenarios/06-group-chat-and-epochs.json
  ```
- [ ] **Minimal, High-Value Tests Only**: Do **not** write mock-heavy unit tests for `PersonaNodeFacade` or `ScenarioRunnerService`.

---

### Ticket `SIM-013A` - Upstream Profile-Capability Broadcast Workflow (Scenario `05`)

- **Scope**: Implement the permanent shared upstream profile-capability sync workflow (`IProfileSyncWorkflow` / `ProfileSyncWorkflow`) in `Percolator.Apps.Chat` so that when a persona rotates and publishes a new profile revision, all active 1:1 contacts receive an updated `ProfileCapabilityDto` over their existing Double Ratchet channels, and wire it into `PersonaNodeFacade`.
- **Architecture Note (`[DESK-07-E]` Alignment)**: `Percolator.Apps.Chat/Features/Profiles/` is the **permanent home** for `IProfileSyncWorkflow` (because `ProfileCapabilityDto`, `ShareProfileCapabilityCommand`, `IChatService.ShareProfileCapabilityAsync`, and `ChatPayloadHandler.HandleProfileCapabilityAsync` all live in `Percolator.Apps.Chat`). Later Desktop `[DESK-07-E]` work will reuse `Percolator.Apps.Chat.Features.Profiles.IProfileSyncWorkflow` rather than creating a duplicate in `Percolator.Application`.
- **Dependencies**: `SIM-013` (Complete).
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests`, `Percolator.Simulator` **ONLY**. **Do NOT modify** `Percolator.Domain`, `Percolator.Application`, `Percolator.Infrastructure`, or `Percolator.Desktop*`.

#### 1. Concrete Changes
1. **New Interface (`Percolator.Apps.Chat/Features/Profiles/IProfileSyncWorkflow.cs`)**:
   ```csharp
   using Percolator.Domain.Common;
   using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

   namespace Percolator.Apps.Chat.Features.Profiles;

   public interface IProfileSyncWorkflow
   {
       ValueTask<DomainResult> ShareProfileWithPeerAsync(
           PublicIdentityId ownerId,
           PublicIdentityId peerId,
           uint revision,
           CancellationToken ct = default);

       ValueTask<DomainResult<int>> BroadcastProfileToActiveContactsAsync(
           PublicIdentityId ownerId,
           uint revision,
           CancellationToken ct = default);
   }
   ```
2. **New Implementation (`Percolator.Apps.Chat/Features/Profiles/ProfileSyncWorkflow.cs`)**:
   - Constructor dependencies (all already registered in DI; zero breaking changes to `ChatService`):
     - `IPeerContactRepository contactRepository`
     - `IChannelRepository channelRepository`
     - `IRelayDirectory relayDirectory`
     - `ILocalIdentityKeyStore identityKeyStore`
     - `ICryptoEngine cryptoEngine`
     - `IChatService chatService`
     - `ILogger<ProfileSyncWorkflow> logger`
   - **`ShareProfileWithPeerAsync(ownerId, peerId, revision, ct)`**:
     1. Load `profileKey = await _identityKeyStore.GetProfileKeyAsync(ownerId, ct)` and `pubKey = await _identityKeyStore.GetIdentityPublicKeyAsync(ownerId, ct)`. If either is null, return `DomainResult.Failure(new DomainError("PROFILE_KEYS_MISSING", "Identity or profile key is missing for owner."))`.
     2. Resolve `directChannel = await _channelRepository.GetDirectByPeerAsync(ownerId, peerId, ct)`. If null, return `DomainResult.Failure(new DomainError("DIRECT_CHANNEL_NOT_FOUND", "No direct channel exists for peer."))`.
     3. Check `directChannel.RelayEndpoint`; if null, return `DomainResult.Failure(new DomainError("RELAY_ENDPOINT_MISSING", "Direct channel has no relay endpoint."))`.
     4. Load `relays = await _relayDirectory.ListAsync(ct)` and match `relay = relays.FirstOrDefault(r => r.Endpoint == directChannel.RelayEndpoint)`. If null, return `DomainResult.Failure(new DomainError("RELAY_NOT_FOUND", "No linked relay matches the direct channel endpoint."))`.
     5. Fetch `triadResult = await _relayDirectory.GetMailboxTokensAsync(ownerId, relay.RelayIdentityId, ct)`. If `!triadResult.IsSuccess || triadResult.Value == null`, return `DomainResult.Failure(triadResult.Error)`.
     6. Compute `blindedLocator = BlindedProfileLocator.Derive(pubKey, profileKey, _cryptoEngine)` and dispatch via `_chatService.ShareProfileCapabilityAsync`:
        ```csharp
        var cmd = new ShareProfileCapabilityCommand(
            directChannel.Id,
            ownerId,
            peerId,
            DeviceId.Primary,
            profileKey,
            blindedLocator,
            triadResult.Value.RoutingToken,
            revision,
            DeliveryRoute.RelayedOneToOne,
            AuthorPublicKey: pubKey,
            SourceEndpoint: directChannel.RelayEndpoint.Value,
            SourceType: ProfileSourceType.Relay);
        return await _chatService.ShareProfileCapabilityAsync(cmd, ct).ConfigureAwait(false);
        ```
   - **`BroadcastProfileToActiveContactsAsync(ownerId, revision, ct)`**:
     1. Verify `profileKey` and `pubKey` exist in `_identityKeyStore`; if either is null, return `DomainResult<int>.Failure(new DomainError("PROFILE_KEYS_MISSING", "Identity or profile key is missing for owner."))`.
     2. Load `contacts = await _contactRepository.GetAllForOwnerAsync(ownerId, ct)`.
     3. Best-effort fan-out: for each contact where `contact.State == ContactState.Active && contact.TrustLevel != PeerTrustLevel.Blocked`:
        - Call `var sendRes = await ShareProfileWithPeerAsync(ownerId, contact.RemotePeerId, revision, ct).ConfigureAwait(false);`
        - If `sendRes.IsSuccess`, increment `sentCount`; otherwise log a warning via `_logger.LogWarning(...)` with the peer ID and error code/description and continue.
     4. Return `DomainResult<int>.Success(sentCount)` (best-effort fan-out so one unreachable/unlinked peer does not fail the entire broadcast).
3. **DI Registration (`Percolator.Apps.Chat/DependencyInjection/ServiceCollectionExtensions.cs`)**:
   - In `AddChatApp`, add `services.AddScoped<IProfileSyncWorkflow, ProfileSyncWorkflow>();`.
4. **Simulator Wiring (`PersonaNodeFacade.cs`)**:
   - Note: `SimulatedPersonaHost.UpdateProfile()` already rotates and persists the new `ProfileKey` via `ILocalIdentityKeyStore.RotateProfileKeyAsync`; no change is needed in `SimulatedPersonaHost.cs`.
   - In `PersonaNodeFacade.ApproveInboundRequestAsync`, replace the duplicated 35-line `ShareProfileCapabilityCommand` block with a call to `profileSync.ShareProfileWithPeerAsync(PublicIdentityId, requesterId, _personaHost.ProfileRevision, ct)` while **preserving best-effort semantics** (if `!shareRes.IsSuccess` or an exception is thrown, log a warning and still return `DomainResult.Success()` since the contact is already approved).
   - In `PersonaNodeFacade.RerollProfileAsync`, after `_personaHost.PublishProfileAsync(ct)` succeeds (`res.IsSuccess`), open a scope on `_personaHost.Services`, resolve `IProfileSyncWorkflow`, and call `await profileSync.BroadcastProfileToActiveContactsAsync(PublicIdentityId, _personaHost.ProfileRevision, ct).ConfigureAwait(false);` (propagate failure if `!broadcastRes.IsSuccess`).
5. **Focused Unit Tests (`Percolator.Apps.Chat.Tests/Features/Profiles/ProfileSyncWorkflowTests.cs`)**:
   - Follow `ChatServiceTests` conventions (**NUnit `[TestFixture]` / `[SetUp]` + `TestDoubles` hand-rolled fakes**; no Moq/NSubstitute).
   - Add 2 focused tests verifying (1) `ShareProfileWithPeerAsync` dispatches `ShareProfileCapabilityCommand` with the expected `Revision`, `ProfileKey`, `BlindedLocator`, and `SourceEndpoint`, and (2) `BroadcastProfileToActiveContactsAsync` sends only to `ContactState.Active` non-blocked contacts and skips `PendingApproval`/`Rejected`/`PendingOutbound`/`Blocked`.

#### 2. Acceptance Criteria
- [x] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj` passes 100%.
- [x] Headless `--replay` for Scenario `05` passes 100% over real localhost TLS 1.3 gRPC:
  ```powershell
  dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj -- --replay source/Percolator.Simulator/Scenarios/05-advanced-chat-and-profiles.json
  ```

#### 3. Implementation Outcome / Deviations (Complete)
- **Pre-existing simulator bug fixed in scope**: `SimulatedPersonaHost.PublishProfileAsync` relied on the legacy `HomeRelay` property, but `AssignHomeRelayAsync` has no callers in the directory-based linking flow, so every publish silently failed `NO_RELAY`. It now resolves the upload target and mailbox-provisioning relay from `IRelayDirectory` linked entries (the same source of truth the drain scheduler uses). `HomeRelay` remains unused legacy state.
- **Pre-existing Apps.Chat bug fixed in scope**: `ChatPayloadHandler.HandleProfileCapabilityAsync` only accepted `http`/`https` source endpoints when resolving the profile-fetch URI, so `percolator://` relay endpoints always produced a null fetch URI and the fetch silently no-oped (`ENDPOINT_REQUIRED` swallowed as non-fatal). The `percolator` scheme is now accepted; the gRPC channel factory already handles it.
- **`RerollProfileStep` now fails hard**: `ScenarioRunnerService` previously discarded the `RerollProfileAsync` result, hiding all publish/broadcast failures. It now throws `ScenarioExecutionException` on failure (consistent with `CreateGroupStep`). Later tickets relying on soft-failure of reroll steps must be aware.
- **Test doubles extended**: shared `FakeRelayDirectory` (TestDoubles) gained `SeedTokens` + a real `GetMailboxTokensAsync` implementation, and `SeedLink` accepts an optional explicit relay identity id. New `InMemoryLocalIdentityKeyStore` and `RecordingChatService` doubles added in `ProfileSyncTestDoubles.cs`.

---

### Ticket `SIM-014` - Swarm File Transfer Wiring & Scenario `08`

- **Status**: Complete (commit `d63e562b`; Scenario `08` passes over real localhost TLS 1.3 gRPC signaling + real `FileTransfer` transport with zero peeking/stubs).
- **Scope**: Wire `Percolator.Apps.FileTransfer` (`IFileTransferActionHandler` & `IFileTransferQueryService`) onto `IPersonaNodeFacade`, implement all file-transfer steps and per-file SHA-256 integrity assertions in `ScenarioRunnerService.cs`, update `08-swarm-file-transfer.json` to use a Group V2 channel (`"SwarmGroup"`), and verify Scenario `08` passes over real localhost TLS 1.3 gRPC signaling + real `FileTransfer` data transport (WebRTC or relay `TransferPipe` are both acceptable for `SIM-014`).
- **Dependencies**: `SIM-013A`.
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Simulator`, `Percolator.Simulator.Tests` **ONLY**. **Do NOT modify** `Percolator.Domain`, `Percolator.Application`, `Percolator.Apps.*`, `Percolator.Infrastructure`, `Percolator.ApplicationIntegrationTests`, or `Percolator.Desktop*` without stopping to ask.
- **Mandatory Stop-and-Ask Rule**: If Scenario `08` exposes a real bug in `Percolator.Apps.FileTransfer` or `Percolator.Infrastructure`, **STOP and ask the user** for narrow scope approval—do **not** hack around it in the simulator.

#### 1. Concrete Changes
1. **File Transfer Facade Adapters (`IPersonaNodeFacade.cs` & `PersonaNodeFacade.cs`)**:
   - `services.AddFileTransferApp()` is already registered in `SimulatedPersonaHost.cs` and `IFileTransferActionHandler` is already resolved in `PersonaNodeFacade.cs`. Note that `IFileTransferActionHandler` and `IFileTransferQueryService` return `ValueTask<...>`. Delegate strictly to the persona's own scoped services:
     - `SetFileTransferIngressEnabledAsync(bool enabled, CancellationToken ct = default)` → enables/disables `_personaHost`'s file-transfer ingress filter (`SimulatedPersonaHost._allowFileTransfers` defaults `false`, which silently drops inbound offers unless enabled on every participating persona).
     - `SetDownloadRateLimitAsync(long? maxBytesPerSecond, CancellationToken ct = default)` → configures the persona's `ITransferRateLimiter` (used for deterministic mid-transfer late-joiner triggering).
     - `InitiateFileTransferAsync(ChannelId channelId, RootDirectoryPath sourceRoot, IReadOnlyList<SanitizedRelativePath> relativePaths, RootBundleName? customBundleName = null, CancellationToken ct = default)` → `Task<DomainResult<TransferSessionId>>` delegating to `IFileTransferActionHandler.InitiateTransferAsync` (resolving recipients from the group/direct channel inside the persona's own scope).
     - `AcceptFileTransferAsync(TransferSessionId sessionId, RootDirectoryPath destinationFolder, CancellationToken ct = default)` → `IFileTransferActionHandler.AcceptTransferAsync(sessionId, destinationFolder, ct: ct)`
     - `PauseFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)` → `IFileTransferActionHandler.PauseTransferAsync(sessionId, ct)`
     - `ResumeFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)` → `IFileTransferActionHandler.ResumeTransferAsync(sessionId, ct)`
     - `CancelFileTransferAsync(TransferSessionId sessionId, TransferTerminationReason reason, CancellationToken ct = default)` → `IFileTransferActionHandler.CancelTransferAsync(sessionId, reason, ct)`
     - `GetFileTransfersAsync(CancellationToken ct = default)` → `Task<IReadOnlyList<TransferSessionReadModel>>` delegating to `IFileTransferQueryService.GetAllTransfersAsync(ct)`
2. **Scenario Models (`ScenarioStepDefinition.cs`)**:
   - Add optional `string? GroupName = null` to `InitiateFileTransferStep` (when set, resolve the channel from `ctx.GroupChannels[GroupName]` instead of a 1:1 direct channel).
   - Add `string ActiveDownloaderAlias` to `InjectLateDownloaderStep` (removes implicit temporal coupling when polling the active downloader's progress).
3. **File Transfer Steps & Assertions (`ScenarioRunnerService.cs`)**:
   - **Zero Cross-Node Session-ID Peeking**: Recipients (`Bob`, `Charlie`) MUST discover their inbound `TransferSessionId` by polling their own `GetFileTransfersAsync()` until an offer matches: `Role == TransferRole.Recipient`, `Status == TransferStatus.PendingConsent`, matching expected initiator `PublicIdentityId`, and matching expected group channel / bundle name. Fail with `ScenarioExecutionException` if zero or multiple offers match at timeout (**15s** offer-arrival timeout, 200ms poll).
   - **Deterministic 2-File Fixture & Temp Layout**: Create a scenario-scoped temp root (`Path.Combine(Path.GetTempPath(), "percolator-sim-scenarios", Guid.NewGuid().ToString("N"))`, cleaned up in `finally`) with `source/` containing two deterministic seeded files totaling 2 MiB (`docs/report.bin` = 512 KiB, `media/clip.bin` = 1,536 KiB), and per-recipient destination subdirectories (`dest/{recipientAlias}/`). Record per-file expected SHA-256 hashes (`Dictionary<string, string>` keyed by relative path) in `ScenarioContext`.
   - `InitiateFileTransferStep`: Enable file-transfer ingress on all scenario personas before initiation, generate the deterministic 2-file fixture, record per-file SHA-256 hashes in `ScenarioContext`, and invoke `InitiateFileTransferAsync` on `"SwarmGroup"` (or direct channel if `GroupName` is null).
   - `AcceptFileTransferStep`: Poll recipient's `GetFileTransfersAsync()` for the matching pending offer (15s timeout), optionally apply a deterministic download rate cap (`196,608` bytes/sec) when a late downloader is scheduled, record the recipient's `dest/{alias}` directory in `ScenarioContext`, and invoke `AcceptFileTransferAsync`.
   - `InjectLateDownloaderStep`: Poll `ActiveDownloaderAlias`'s `GetFileTransfersAsync()` (30s timeout, 200ms poll) until `TotalBytes > 0 && (double)DownloadedBytes / TotalBytes >= ProgressThreshold` (`0.5`), then poll `LateJoinerAlias`'s `GetFileTransfersAsync()` for its matching pending offer, record its `dest/{alias}` directory, and invoke `AcceptFileTransferAsync` (and lift any temporary download cap on `ActiveDownloaderAlias` afterward if desired).
   - `PauseFileTransferStep`, `ResumeFileTransferStep`, `CancelFileTransferStep`: Select the persona's single active (non-terminal) transfer via `GetFileTransfersAsync()` (throw `ScenarioExecutionException` if 0 or >1 match) and delegate to `Pause`/`Resume`/`CancelFileTransferAsync` (mapping cancel to `TransferTerminationReason.UserCancelled`). Scenario `08` does not need to cancel the transfer that must complete.
   - `AssertFileTransferCompletedAssertion`: Poll `GetFileTransfersAsync()` (**45s** timeout, 200ms poll) until the recipient's transfer satisfies: `Status is TransferStatus.Seeding or TransferStatus.Completed`, `CompletedChunks == TotalChunks`, `TotalChunks > 0`, `DownloadedBytes == TotalBytes`, all expected relative output files exist in `dest/{alias}`, and zero `*.percolator-part` files remain. (Do **not** check `CompletedAtUtc`, which is not set on entering `Seeding`.)
   - `AssertFileIntegrityVerifiedAssertion`: Compute SHA-256 of each downloaded file in `dest/{alias}` and assert exact match against every per-file SHA-256 recorded in `ScenarioContext`.
4. **Update `08-swarm-file-transfer.json`**:
   - Establish pairwise handshakes (`Alice`–`Bob`, `Alice`–`Charlie`, `Bob`–`Charlie`), `CreateGroup` (`"SwarmGroup"` with `["Bob", "Charlie"]`), `AcceptGroupInvite` for both `Bob` and `Charlie`, `InitiateFileTransfer` with `"groupName": "SwarmGroup"`, `AcceptFileTransfer` for `Bob`, and `InjectLateDownloader` for `Charlie` with `"activeDownloaderAlias": "Bob"` and `"progressThreshold": 0.5`.

#### 2. Acceptance Criteria
- [x] Zero `// Graceful step handling` or `// Passed` stubs remain in `ScenarioRunnerService.cs`.
- [x] Headless `--replay` for Scenario `08` passes all completion, per-file SHA-256 integrity, and zero-error assertions over real localhost TLS 1.3 gRPC signaling + real `FileTransfer` transport:
  ```powershell
  dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/08-swarm-file-transfer.json
  ```
- [x] **Minimal, High-Value Tests Only**: Do **not** write mock-heavy unit tests for `PersonaNodeFacade` or `ScenarioRunnerService`.

---

### Ticket `SIM-015` - Downstream Harness Repair & Full-Solution Gate

- **Scope**: Modernize `Percolator.ApplicationIntegrationTests` (`TestRelayServer.cs`, `TestPersonaNode.cs`, and affected group/file-transfer integration tests) to use the real `CRYPTO-001`–`INFRA-001` production APIs (`IGroupLifecycleService`, `IDbContextFactory<PercolatorDbContext>`, real `Signal.Interop` `IssueAuthCredential`), preserving **all** existing integration test coverage, so `dotnet test source/Percolator.sln --no-restore` passes with zero failures.
- **Dependencies**: `SIM-014` (Complete).
- **Coverage Policy**: Application integration tests remain first-class automated regression coverage even where Simulator scenarios overlap; **preserve and modernize all existing tests**—do **not** retire or delete duplicated scenarios in `SIM-015`.
- **Allowed Projects to Modify / Compile Scope**: `Percolator.ApplicationIntegrationTests` **ONLY** (verified baseline: `Percolator.Desktop`, `Percolator.Desktop.Tests`, `Percolator.Simulator`, and `Percolator.Simulator.Tests` already compile and pass; `Percolator.Web` is not in `Percolator.sln`). Touch `Percolator.Desktop*` only if the full-solution gate subsequently proves them broken; otherwise leave them untouched. **Do NOT modify** `Percolator.Domain`, `Percolator.Application`, `Percolator.Apps.*`, `Percolator.Infrastructure`, or `Percolator.Simulator` without stopping to ask.
- **Mandatory Stop-and-Ask Rule**: If harness repair exposes a real runtime defect in `Domain`, `Application`, `Apps.*`, `Infrastructure`, or `Simulator`, do **not** patch around it in the test harness—STOP with the minimal failing test, exception, and implicated upstream API, and request narrow scope expansion.

#### 1. Verified Baseline Compile-Error Inventory (14 Errors)
Before implementation, rerun `dotnet build source/Percolator.ApplicationIntegrationTests/Percolator.ApplicationIntegrationTests.csproj --no-restore` and update this section if the inventory differs:
- **`TestRelayServer.cs`**:
  - Lines 106–107: `SqliteRelayProfileRepository` / `SqliteRelayLedgerRepository` passed `PercolatorDbContext` instead of `IDbContextFactory<PercolatorDbContext>`.
  - Line 151: `AnonymousGroupRelayEndpoint` missing `IRelayServerSecretParamsProvider` before `relayIdentityId`.
- **`TestPersonaNode.cs`**:
  - Lines 481, 518: deleted `AuthCredentialMacBytes`.
  - Line 546: deleted `IGroupReceiverSessionRepository`.
  - Lines 593–605: deleted `RelayGroupLedger.ComputeReadChallenge`, `ComputeMutationChallenge`, `ZkProofClass`, `IZkProofEngine.GenerateGroupPresentation`.
  - Lines 643, 653: deleted `IGroupSenderKeyRepository` and `GroupSenderKeyRatchet`.

#### 2. Concrete Changes (`Percolator.ApplicationIntegrationTests`)
1. **`Harness/TestRelayServer.cs`** (mirror `SimulatedRelayHost.cs`):
   - Pass `IDbContextFactory<PercolatorDbContext>` into both `SqliteRelayProfileRepository` and `SqliteRelayLedgerRepository`.
   - Register/construct `ZkgroupCryptographyService`, `RelayServerSecretParamsProvider`, and `RelayAciIdentityKeyPinStore`.
   - Seed relay server secret params via `IRelayServerSecretParamsProvider.GetOrCreateAsync(relayIdentityId)` during startup.
   - Pass `serverSecretParamsProvider`, `aciPinStore`, and `zkEngine` into `AuthenticatedRelayEndpoint` (so real `IssueAuthCredential` RPC works at runtime), and pass `serverSecretParamsProvider` into `AnonymousGroupRelayEndpoint` before `relayIdentityId`.
   - Keep existing `InMemoryRelayIdentityKeyStore` as-is (no SQLite identity store rewrite needed).
2. **`Harness/TestPersonaNode.cs`** (delegate to production `IGroupLifecycleService`—zero protocol bypasses):
   - Rewrite group helpers as orchestration wrappers over `IGroupLifecycleService` (already registered via `AddChatApp()`). Do **not** directly call `IAnonymousGroupRelayClient`, fabricate `GroupCredentials`, forge all-active membership, or manually rotate sender-key ratchets:
     - `CreateGroupAsync` (may retain current test-facing signature to minimize call-site churn): delegate to `IGroupLifecycleService.CreateGroupAsync(new CreateGroupCommand(creatorId, title, relayEndpoint, inviteeIds))`.
     - Replace `JoinGroupAsync` with `AcceptGroupInvitationAsync(ChannelId channelId, TimeSpan timeout)`: poll the invitee's own `IGroupInvitationRepository` for the pending invitation targeting `channelId`, then call `IGroupLifecycleService.AcceptGroupInvitationAsync(new AcceptGroupInvitationCommand(invitationId, accepterId))`.
     - Add `WaitForGroupMembershipAsync` polling the node's own `IChannelRepository` until the expected active-member set / epoch converges through normal drain and inbound `GroupChangeDto` processing.
     - Rewrite `EvictGroupMemberAsync` to delegate directly to `IGroupLifecycleService.EvictGroupMemberAsync(new EvictGroupMemberCommand(channelId, actorId, targetMemberId))`.
   - **Credential-Issuance Runtime Invariant**: Personas must have linked the relay (`LinkRelayAsync`) and published pre-key bundles before group creation so `RelayAciIdentityKeyPinStore` can validate first-use proof-of-possession during `IssueAuthCredential`.
3. **Retire `WaitForGroupReceiverSessionAsync` & Update Call Sites**:
   - Delete `WaitForGroupReceiverSessionAsync` and all call sites—do **not** replace it with native `libsignal` sender-key ID introspection.
   - Initial sender-key distribution and post-eviction rotation are intentionally lazy (triggered by the first outbound group payload). Assert behavioral outcomes instead (remaining member receives/decrypts message or system notice; evicted member cannot decrypt post-eviction content; file-transfer consent/session succeeds).
   - Specifically in `GroupV2_EvictCharlie_EpochRotation_ImmediatelyRevokesCertAndRejectsRequests`, delete the `minKeyId: 2` wait (`SendMemberLeftSystemNoticeAsync` is itself a group broadcast and triggers lazy rotated-key distribution).

#### 3. Acceptance Criteria
- [ ] From the repository root, `dotnet test source/Percolator.sln --no-restore --verbosity minimal` exits with code `0` and **zero failed tests** (pre-existing platform-conditioned skips such as `PeerGrpcTofuRoundTripTests` on Windows are acceptable; `SIM-015` must not introduce new skips or delete coverage).

#### 4. Implementation Outcome & Approved Deviations
- **Harness migration** completed as specified: `TestRelayServer` uses `IDbContextFactory<PercolatorDbContext>` and real relay security services; `TestPersonaNode` group helpers delegate to production `IGroupLifecycleService`; `WaitForGroupReceiverSessionAsync` and call sites retired. A `DeferredAppRouter` wrapper in the harness was required to break the eager activation-time DI cycle (`IAppRouter` → payload handlers → payload sending → group-key distribution → `IHandshakeService` → `IAppRouter`); this is harness-only wiring, not a production bypass.
- **Deviation — file-transfer finalization race (test-only fix)**: `TransferSession.RecordPreVerifiedChunk` transitions to `Seeding` inside the in-memory commit, but `DiskChunkAssembler` moves `.percolator-part` files to final paths *after* the commit, so observers can see `Seeding` while finalization is in flight. Post-`Seeding` assertions in `FileTransferEndToEndIntegrationTests` were changed to poll for final-path existence + SHA-256 match instead of immediate hashing. No production change: the timing is inherent to the commit/finalize ordering and harmless in production.
- **Deviation — approved upstream scope expansion (responder channel defect)**: `MultiExchange_Option3A_ChannelAndRatchetIsolation_And_SameRelayReplies` exposed a real defect in `Percolator.Application`: for an already-trusted contact handshaking over a second relay, nothing created the responder's per-exchange `DirectChannel` (creation was coupled to the one-time contact-approval flow). Fixed per user-approved expansion:
  - `Ingress/InboundEnvelope.cs`: optional trailing `RelayEndpoint? RelayEndpoint = null` on `InboundHandshakeEnvelope`.
  - `Delivery/MailboxDrainService.cs`: populates `RelayEndpoint` from the trusted local `MailboxDrainTarget.Endpoint` (never a peer-supplied field).
  - `Handshake/HandshakeService.cs`: `ProcessActiveInvitationAsync` derives the relay-scoped `ChannelId`, creates/activates the responder `DirectChannel` after X3DH succeeds (preserving SIM-008's anti-forgery invariant), and passes the scoped ID to the 0-RTT `InboundPayloadContext`.
  - `Percolator.Application.Tests`: regression test `ReceiveInvitationAsync_TrustedContactWithRelayEndpoint_CreatesRelayScopedActiveChannel`; construction sites updated for the new `IChannelRepository` constructor parameter.
- **Group-eviction revocation events (SIM-014 follow-through)**: `GroupLifecycleService` publishes `GroupMemberRemovedApplicationEvent` on both the actor-side eviction path (after relay commit) and the convergence path (before/after active-member diff in `ReconcileFromRelayAsync`), with focused unit coverage in `GroupLifecycleServiceTests`.

---

### Ticket `SIM-015A` - Final End-to-End Fidelity, Zero-Peeking & Hygiene Gate

- **Scope**: Final mandatory AI self-audit across the entire solution proving **zero memory peeking**, **zero network/protocol bypasses**, zero stubs/no-ops, and 100% green tests before declaring the plan complete.
- **Dependencies**: `SIM-015`.
- **Self-Audit Checklist (Must Pass 100% — Zero Exceptions)**:
  1. **Zero Memory Peeking & Zero Cross-Node Container Access** (all commands must return **0 matches**):
     ```powershell
     # No WorldState / cross-node lookup anywhere in Simulator C#
     git grep -n "WorldState\|_worldState" -- "source/Percolator.Simulator/**/*.cs"

     # No DI container or IHost exposed on node facade contracts
     git grep -n "IServiceProvider\|IHost" -- source/Percolator.Simulator/Features/Nodes/IPersonaNodeFacade.cs source/Percolator.Simulator/Features/Nodes/IExchangeNodeFacade.cs

     # No CreateScope() outside a node's own host/facade (zero container peeking in Scenarios, Presets, or ViewModels)
     git grep -n "CreateScope(" -- source/Percolator.Simulator/Features/Scenarios/ source/Percolator.Simulator/Features/PersonaInspector/ source/Percolator.Simulator/Features/ExchangeInspector/
     ```
  2. **Zero Network / Protocol Bypasses, Stubs, or No-Ops** (all commands must return **0 matches**):
     ```powershell
     # No stubbed assertions, silent no-op steps, or out-of-band ChannelId fabrication
     git grep -n "// Graceful step handling\|// Passed\|DeterministicForDirect" -- source/Percolator.Simulator/Features/Scenarios/

     # No manual crypto engine instantiation, direct relay gRPC bypasses, or Lazy<T> DI hacks
     git grep -n "new .*SignalCryptoEngine\|AnonymousGroupRelayServiceClient\|Lazy<" -- "source/Percolator.Simulator/**/*.cs"
     ```
  3. **End-to-End Real-Network Scenarios**: Run headless `--replay` for Scenarios `02`, `03`, `04`, `05`, `06`, and `08` over real localhost TLS 1.3 gRPC—confirm 100% pass with zero errors. **Note (Windows)**: Pass `--framework net10.0-windows10.0.19041.0` when invoking `dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay <scenario>` because `Percolator.Simulator` multi-targets and we are testing on Windows.
  4. **Full Solution Build & Test**: Run `dotnet test source/Percolator.sln` and verify 100% green across all test projects.
  5. **Repo Hygiene**: Run `git status` and confirm zero 0-byte, `.new`, `.bak`, or orphaned duplicate files.

---

## 5. Future Epic: PQXDH (ML-KEM-1024) Post-Quantum Handshake (`PQXDH-001` through `PQXDH-005A`)

> **Prerequisite**: Complete `SIM-015A` first so PQXDH is built on top of a 100% green solution and real-network Simulator regression suite.
> **Interop Hint**: Native `libsignal` ML-KEM-1024 (Kyber-1024) is **already compiled, tested, and vendored** in `source/vendor/Signal.Interop/`. Read `source/vendor/Signal.Interop/readme.md` for exact signatures—do **not** use reflection and always use the `SignalCrypto.MlKem1024*Length` constants (never hardcode `1568`):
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
> - **Hard break (no classical X3DH fallback, no EF migrations)**: PQXDH is mandatory; delete classical `DeriveX3dhMasterSecret` in favor of `DerivePqxdhMasterSecret` so zero non-PQ handshake path remains.
> - **PQ signature**: `sig_PQPK = Ed25519Sign(identityPrivateKey, pqPreKeyPublic.Span)` directly over the 1569-byte `PqPreKeyPublicBytes` (which already carries `libsignal`'s `0x08` Kyber-1024 prefix).
> - **Key derivation**: `F = 0xFF × 32`, `IKM = F || DH1 || DH2 || DH3 || [DH4] || SS`, `SK = HKDF-SHA512(salt = 0^64, IKM, info = "PQXDH_CURVE25519_SHA-512_CRYSTALS-KYBER-1024", len = 32)`, `AD = IK_A || IK_B || PQPK_B` (1,633 bytes).
> - **Last-resort `PQSPK` vs. `PQOPK`**: `PQOPK`s (pool size `100`, matching `Signal-Server` `SetOneTimeKemSignedPreKeys`) are atomically deleted on dispense (Relay) and on decapsulate (Responder); last-resort `PQSPK` (`SetKemLastResortPreKey`) is dispensed without deletion when `PQOPK`s are exhausted and retained by the Responder until rotated.

---

### Ticket `PQXDH-001` — Post-Quantum Handshake Domain Contracts (`Percolator.Domain`)

- **Dependencies**: `SIM-015A`.
- **Allowed Projects to Modify**: `Percolator.Domain`, `Percolator.Domain.Tests` **ONLY**. Do **not** edit `Application`, `Apps.*`, `Infrastructure`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*` (downstream compile breakage is expected and owned by later tickets).
- **Must Compile & Pass Testing**: `Percolator.Domain` and `Percolator.Domain.Tests` **ONLY** (`dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore`).
- **Zero Primitive Obsession & Stop-and-Ask**: Zero naked `byte[]`, `Guid`, or raw `uint` PQ key IDs on Domain ports/records. If an unforeseen Domain conflict arises, STOP and ask the user.
- **Concrete Changes**:
  1. **New Value Objects (`Percolator.Domain/Security/ValueObjects/` & `Percolator.Domain/Identities/ValueObjects/`)**:
     - `PqPreKeyId` (`readonly record struct PqPreKeyId(uint Value)`, matching `SignedPreKeyId`).
     - `[ByteArray]` value objects: `PqPreKeyPublicBytes` (1,569 bytes), `PqPreKeyPrivateBytes` (3,169 bytes, `ISensitiveSecret` with `Zeroize()`), `PqKemCiphertextBytes` (1,569 bytes), `PqSharedSecretBytes` (32 bytes, `ISensitiveSecret` with `Zeroize()`).
  2. **Update `ICryptoEngine` (`Percolator.Domain/Security/Ports/ICryptoEngine.cs`)**:
     - Delete `DeriveX3dhMasterSecret` and replace with `DerivePqxdhMasterSecret(ReadOnlySpan<byte> dh1, ReadOnlySpan<byte> dh2, ReadOnlySpan<byte> dh3, ReadOnlySpan<byte> dh4OrEmpty, ReadOnlySpan<byte> pqSharedSecret)` (using `F = 0xFF × 32` + `HKDF-SHA512`).
     - Add `(PqPreKeyPrivateBytes PrivateKey, PqPreKeyPublicBytes PublicKey) GeneratePqPreKeyPair()`, `(PqKemCiphertextBytes Ciphertext, PqSharedSecretBytes SharedSecret) PqKemEncapsulate(PqPreKeyPublicBytes publicKey)`, and `PqSharedSecretBytes PqKemDecapsulate(PqPreKeyPrivateBytes privateKey, PqKemCiphertextBytes ciphertext)`.
  3. **Update `PreKeyBundle`, `HandshakeHeader`, `X3dhAgreement`, `IPrivatePreKeyStore`, & `RelayHostedPreKeyBundle`**:
     - `PreKeyBundle` (`Percolator.Domain/Identities/ValueObjects/PreKeyBundle.cs`): Add `PqPreKeyId PqPreKeyId`, `PqPreKeyPublicBytes PqPreKeyPublic`, and `DeviceLinkProof PqPreKeySignature` (matching `SignedPreKeySignature`).
     - `HandshakeHeader` (`Percolator.Domain/Security/ValueObjects/HandshakeHeader.cs`): Add `PqPreKeyId PqPreKeyId` and `PqKemCiphertextBytes PqKemCiphertext`.
     - `X3dhInitiatorResult` & `X3dhAgreement` (`Percolator.Domain/Security/X3dhAgreement.cs`): Add `PqPreKeyId PqPreKeyIdUsed` and `PqKemCiphertextBytes PqKemCiphertext` to `X3dhInitiatorResult`; in `Initiate`, verify `Ed25519(IK_B, PQPK_B, sig_PQPK)`, call `PqKemEncapsulate`, compute `DerivePqxdhMasterSecret`, and zeroize `SS`; in `Receive`, accept `PqPreKeyPrivateBytes` + `PqKemCiphertextBytes`, call `PqKemDecapsulate`, compute `DerivePqxdhMasterSecret`, and zeroize `SS`.
     - `IPrivatePreKeyStore` (`Percolator.Domain/Identities/Ports/IPrivatePreKeyStore.cs`): Add `StoredPqPreKey(PqPreKeyId KeyId, PqPreKeyPrivateBytes PrivateKey, PqPreKeyPublicBytes PublicKey, DeviceLinkProof Signature, bool IsLastResort, DateTimeOffset CreatedAtUtc)` (returning **both** private and public halves so the responder can reconstruct `AD = IK_A || IK_B || PQPK_B`) and `PqPreKeyMaterial(PqPreKeyId KeyId, PqPreKeyPrivateBytes PrivateKey, PqPreKeyPublicBytes PublicKey, DeviceLinkProof Signature)`. Add `StorePqSignedPreKeyAsync`, `GetPqSignedPreKeyAsync`, `TryConsumePqOneTimePreKeyAsync`, `StorePqOneTimePreKeysAsync`, `CountAvailablePqOneTimePreKeysAsync`, and `GetNextPqPreKeyIdAsync`.
     - `RelayHostedPreKeyBundle` (`Percolator.Domain/Delivery/Hosting/RelayHostedPreKeyBundle.cs`): Store last-resort `PqLastResortPreKey` (`PqPreKeyId`, `PqPreKeyPublicBytes`, `DeviceLinkProof`) + pool of `HostedPqOneTimePreKey`s; dispense 1 `PQOPK` (atomically deleting it) or fall back to `PQSPK` (without deleting it).
  4. **Unit Tests**: Update `Percolator.Domain.Tests` (including `X3dhAgreementTests` and `RelayHostedPreKeyBundleTests` for `PQOPK` consumption + `PQSPK` fallback).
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
  1. **`PreKeyMaintenanceService`**: Generate, sign (`Ed25519` over 1,569-byte `PqPreKeyPublicBytes`), store, publish, and replenish 1 last-resort `PQSPK` (rotated on the same cadence as `SPK`) + pool of `100` single-use `PQOPK`s (matching `Signal-Server` `SetOneTimeKemSignedPreKeys`).
  2. **`InboundHandshakeEnvelope` (`Percolator.Application/Ingress/InboundEnvelope.cs`)**: Add `PqPreKeyId PqPreKeyId` and `PqKemCiphertextBytes PqKemCiphertext`.
  3. **`HandshakeService` (`Percolator.Application/Handshake/HandshakeService.cs`)**:
     - Initiator: Verify `sig_PQPK`, run `X3dhAgreement.Initiate` (ML-KEM-1024 encapsulate), construct `AD = IK_A || IK_B || PQPK_B` (1,633 bytes) for 0-RTT AEAD encryption, and pack `PqPreKeyId` + `PqKemCiphertext` into `HandshakeHeader`.
     - Responder: Look up PQ key via `TryConsumePqOneTimePreKeyAsync(ownerId, deviceId, pqPreKeyId)` first; if null, fall back to `GetPqSignedPreKeyAsync(ownerId, deviceId, pqPreKeyId)` (last-resort `PQSPK`, **not** deleted). Reconstruct `AD = IK_A || IK_B || storedPqKey.PublicKey` (1,633 bytes), run `X3dhAgreement.Receive`, and zeroize `SS` + private key bytes.
  4. **Unit Tests** (`NUnit` + `TestDoubles` fakes): Update `Percolator.Application.Tests` and `Percolator.Apps.Chat.Tests`; add focused tests for `PQOPK` single-use consumption, `PQSPK` last-resort reuse, and `AD` tamper rejection.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.

---

### Ticket `PQXDH-002A` — Application & Apps.Chat PQXDH Self-Audit Gate

- **Dependencies**: `PQXDH-002`.
- **Allowed Projects to Modify**: `Percolator.Application*`, `Percolator.Apps.Chat*` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application*`, and `Percolator.Apps.Chat*`.
- **Self-Audit Checklist**:
  1. All 3 test projects (`Domain.Tests`, `Application.Tests`, `Apps.Chat.Tests`) exit `0` with `0` failures.

---

### Ticket `PQXDH-003` — ML-KEM-1024 Crypto Engine & Session Wire Framing (`Percolator.Infrastructure`)

- **Dependencies**: `PQXDH-002A`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests` **ONLY**. Do **not** edit `Domain`, `Application`, `Apps.*`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application*`, `Percolator.Apps.*`, and `Percolator.Infrastructure` crypto/session unit tests (`Percolator.Infrastructure` full build completes in `PQXDH-004`).
- **Zero DLL Reflection Rule**: Read `source/vendor/Signal.Interop/readme.md`; use `SignalCrypto.MlKem1024*Length` constants (`3169` / `1569` / `1569` / `32`).
- **Concrete Changes**:
  1. **`SignalCryptoEngine.cs`**: Implement `GeneratePqPreKeyPair`, `PqKemEncapsulate`, `PqKemDecapsulate` delegating directly to `SignalCrypto.MlKem1024*` (zero custom PQ math, zeroizing secret buffers) and `DerivePqxdhMasterSecret` using `F = 0xFF × 32` + `HKDF.DeriveKey(HashAlgorithmName.SHA512, ...)` with info `"PQXDH_CURVE25519_SHA-512_CRYSTALS-KYBER-1024"`.
  2. **`session.proto` & `ProtobufSessionWirePacker.cs`**: Add `uint32 pq_prekey_id = 6;` and `bytes pq_kem_ciphertext = 7;` to `HandshakeInvitationPackageProto` and round-trip them in `ProtobufSessionWirePacker`.
  3. **Unit Tests**: Add real native ML-KEM-1024 + PQXDH handshake round-trip tests in `Percolator.Infrastructure.Tests`.
- **Acceptance Criteria**:
  - [ ] `SignalCryptoEngine` and `ProtobufSessionWirePacker` PQXDH round-trip tests pass in `Percolator.Infrastructure.Tests`.

---

### Ticket `PQXDH-004` — PQXDH Relay Wire & SQLite Persistence (`Percolator.Infrastructure` & `Percolator.Domain.IntegrationTests`)

- **Dependencies**: `PQXDH-003`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Domain.IntegrationTests` **ONLY**. Do **not** edit `Domain`, `Application`, `Apps.*`, `ApplicationIntegrationTests`, `Simulator`, or `Desktop*`.
- **Must Compile & Pass Testing**: `Percolator.Domain*`, `Percolator.Application*`, `Percolator.Apps.*`, `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, and `Percolator.Domain.IntegrationTests` (this layer and all layers below it).
- **Pre-Release Hard Break**: Update EF Core entities and `PercolatorDbContext.OnModelCreating` cleanly using `IDbContextFactory<PercolatorDbContext>` — **zero EF migrations**.
- **Concrete Changes**:
  1. **`authenticated_relay.proto`**: Add `PqPreKeyProto` (`uint32 key_id = 1; bytes public_key = 2; bytes signature = 3;`); add `pq_last_resort_prekey` + `repeated PqPreKeyProto pq_one_time_prekeys` to `PublishPreKeyBundleRequest`; add `uint32 pq_one_time_prekey_count` to `GetPreKeyStatusResponse`; add `uint32 pq_prekey_id`, `bytes pq_prekey`, and `bytes pq_prekey_signature` to `PreKeyBundleProto`.
  2. **`AuthenticatedRelayEndpoint.cs` & `GrpcRelayPreKeyClient.cs`**: Publish, count, and dispense `PQOPK` (atomic delete) with fallback to `PQSPK` (retained).
  3. **`SqlitePrivatePreKeyStore.cs` & `SqliteRelayPreKeyRepository.cs`**: Persist `PqSignedPreKeys` / `PqOneTimePreKeys` via `IDbContextFactory<PercolatorDbContext>` (returning both private and public halves on responder lookup).
  4. **Tests**: Update `Percolator.Infrastructure.Tests` and `Percolator.Domain.IntegrationTests` to pass 100%.
- **Acceptance Criteria**:
  - [ ] `dotnet test source/Percolator.Domain.Tests/Percolator.Domain.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Application.Tests/Percolator.Application.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Apps.Chat.Tests/Percolator.Apps.Chat.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Infrastructure.Tests/Percolator.Infrastructure.Tests.csproj --no-restore` exits `0`.
  - [ ] `dotnet test source/Percolator.Domain.IntegrationTests/Percolator.Domain.IntegrationTests.csproj --no-restore` exits `0`.

---

### Ticket `PQXDH-004A` — Infrastructure PQXDH Self-Audit Gate

- **Dependencies**: `PQXDH-004`.
- **Allowed Projects to Modify**: `Percolator.Infrastructure*`, `Percolator.Domain.IntegrationTests` **ONLY** (bug fixes only).
- **Must Compile & Pass Testing**: All Domain, Application, Apps.*, Infrastructure, and Domain.IntegrationTests projects.
- **Self-Audit Checklist**:
  1. `git grep -n "DeriveX3dhMasterSecret" -- source/Percolator.Infrastructure/` returns **0 matches**.
  2. All 5 test projects from `PQXDH-004` exit `0` with `0` failures.

---

### Ticket `PQXDH-005` — Simulator, Integration Tests & Full-Solution PQXDH Gate

- **Dependencies**: `PQXDH-004A`.
- **Allowed Projects to Modify**: `Percolator.ApplicationIntegrationTests`, `Percolator.Simulator`, `Percolator.Simulator.Tests`, `Percolator.Desktop*` (only if broken). Do **not** edit `Domain`, `Application`, `Apps.*`, or `Infrastructure` without stopping to ask.
- **Must Compile & Pass Testing**: **Entire solution** (`source/Percolator.sln`) + all 6 Simulator headless scenarios.
- **Concrete Changes**:
  1. Update `Percolator.Simulator` (`SimulatedPersonaHost.cs`, `PersonaCryptoStateReadModel`, `PersonaCryptoTabView`) to publish `PQSPK`/`PQOPK` and surface PQ pool counts.
  2. Update `Percolator.ApplicationIntegrationTests` (`TestPersonaNode.cs`, if needed) for PQXDH pre-key publishing.
  3. Run all 6 headless scenarios on Windows (`--framework net10.0-windows10.0.19041.0`) over real localhost TLS 1.3 gRPC (`02`, `03`, `04`, `05`, `06`, `08`).
  4. Run `dotnet test source/Percolator.sln --no-restore --verbosity minimal` — `0` failures.
- **Acceptance Criteria**:
  - [ ] All 6 Simulator headless scenarios (`02`, `03`, `04`, `05`, `06`, `08`) pass 100% with `--framework net10.0-windows10.0.19041.0`.
  - [ ] `dotnet test source/Percolator.sln --no-restore --verbosity minimal` exits `0` with `0` failed tests.

---

### Ticket `PQXDH-005A` — Final PQXDH Verification & Hygiene Gate

- **Dependencies**: `PQXDH-005`.
- **Allowed Projects to Modify**: None (audit gate only; fix only if gate fails).
- **Must Compile & Pass Testing**: Entire solution (`source/Percolator.sln`) + all 6 Simulator scenarios.
- **Self-Audit Checklist**:
  1. `git grep -n "DeriveX3dhMasterSecret" -- source/` returns **0 matches**.
  2. `dotnet test source/Percolator.sln --no-restore --verbosity minimal` exits `0` with `0` failures.
  3. `git status` confirms zero 0-byte, `.new`, `.bak`, or stray files.


