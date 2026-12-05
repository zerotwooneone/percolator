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

## 4. Greenfield Implementation Plan (SIM-001 through SIM-014A)

> [!IMPORTANT] Strict Layer-Scope Guardrail (All Tickets)
> Modify **ONLY** the projects explicitly listed in a ticket's **Allowed Projects to Modify / Compile Scope**. Do **NOT** edit downstream layers (`Percolator.Desktop*`, `Percolator.Simulator*`, `Percolator.ApplicationIntegrationTests`, `Percolator.Web`) during an inner-layer ticket—downstream compile breakage is expected and owned by later tickets.

```mermaid
flowchart TD
    SIM001["SIM-001: Foundation Teardown, R3 Setup, Theme & Platform Abstractions"]
    SIM002["SIM-002: Node Host Decoupling, gRPC Interceptors & Scoped Node Facades"]
    SIM003["SIM-003: Free-Threaded UI State Services & Application DI"]
    SIM004["SIM-004: 4-Pane Workbench Shell, Top Bar, Left Topology Rail & Dialogs"]
    SIM005["SIM-005: Contextual Inspectors (Persona & Exchange) with All Interactive Tabs"]
    SIM006["SIM-006: Telemetry Bottom Dock, Presets, Headless Runner (02-06, 08) & Gate"]
    SIM007["SIM-007: Group V2 Alignment — Percolator.Domain & Unit Tests"]
    SIM008["SIM-008: Group V2 Alignment — Percolator.Application, Apps.Chat & Unit Tests"]
    SIM009["SIM-009: Group V2 Alignment — Percolator.Infrastructure & Unit Tests"]
    SIM009A["SIM-009A: Infrastructure Self-Audit & Protocol Wire Gate"]
    SIM010["SIM-010: Simulator Group V2 Integration & Group Scenario Fidelity"]
    SIM010A["SIM-010A: Simulator Group V2 Self-Audit & Anti-Peeking Gate"]
    SIM011["SIM-011: Core DDD Cleanup — IntroductionConsentId (Domain → Apps.Chat → Infra)"]
    SIM011A["SIM-011A: Core DDD Cleanup Self-Audit Gate"]
    SIM012["SIM-012: Simulator Facade, ReadModels & Core Cleanup"]
    SIM013["SIM-013: Scenario Harness Real Assertions & Strict 1:1 Routing"]
    SIM014["SIM-014: Swarm File Transfer Wiring (08) & Full-Solution Gate"]
    SIM014A["SIM-014A: Final End-to-End Fidelity, Zero-Peeking & Hygiene Gate"]

    SIM001 --> SIM002
    SIM002 --> SIM003
    SIM003 --> SIM004
    SIM002 --> SIM004
    SIM004 --> SIM005
    SIM003 --> SIM005
    SIM005 --> SIM006
    SIM003 --> SIM006
    SIM006 --> SIM007
    SIM007 --> SIM008
    SIM008 --> SIM009
    SIM009 --> SIM009A
    SIM009A --> SIM010
    SIM010 --> SIM010A
    SIM010A --> SIM011
    SIM011 --> SIM011A
    SIM011A --> SIM012
    SIM012 --> SIM013
    SIM013 --> SIM014
    SIM014 --> SIM014A
```

---

### Ticket `SIM-001` - Foundation Teardown, R3 Avalonia Setup, Dark Theme & Platform Abstractions

**Status: Implemented.** The legacy card-based UI, state bus, RAM-peeking coordinators, and retired discovery subsystem were fully deleted, and the project was modernized onto compiled XAML bindings with R3 v1.3.1 (`UseR3()`, unhandled-exception handler, `TimeProvider` singleton) and a spec-compliant `ViewModelBase` exposing a `DisposableBag`. A dark IDE theme (`Theme/SimulatorDarkTheme.axaml`) delivering the full semantic color and corner-radius token set is merged in `App.axaml`, and platform abstractions for dialogs, clipboard, file picking, and source-generated modal windowing (`Percolator.Common.Windowing`) are in place alongside the leak-free `PngBytesToBitmapConverter`. This established the clean foundation on which all subsequent simulator work depends.

---

### Ticket `SIM-002` - Node Host Decoupling, gRPC Wire Telemetry Interceptors & Scoped Node Facades

**Status: Implemented.** `SimulatedPersonaHost` was decoupled into an isolated pure client managing `0..N` linked Exchanges with zero world-state or cross-container access, while `SimulatedRelayHost` gained canonical port leasing (`5100-5199` via `IPortReservationService`), live `RelayHostingPolicy` hot-reload, and strictly opaque CQRS query services. Client- and server-side gRPC interceptors now emit structured `ProtocolTelemetryEvent` wire telemetry, and `NetworkControlGrpcInterceptor` enforces global traffic pause, latency/jitter injection, and packet-drop chaos on the real TLS wire path. The `IPersonaNodeFacade` and `IExchangeNodeFacade` scoped facades were introduced as the exclusive control surface for all interactive and headless scenario execution.

---

### Ticket `SIM-003` - Free-Threaded UI State Services & Core Application DI

**Status: Implemented.** The four free-threaded UI State Services — topology, network control, protocol telemetry, and notification toasts — were implemented in strict compliance with the UISS specification: zero Avalonia threading coupling, lock-protected mutation with out-of-lock reactive publication, and strictly read-only reactive projections. All node factories, state services, platform services, and ViewModels are registered in the `App.axaml.cs` composition root, giving the simulator a single coherent dependency-injection backbone shared by the interactive workbench and headless runner.

---

### Ticket `SIM-004` - 4-Pane Workbench Shell, Top Global Action Bar, Left Topology Rail & Creation Dialogs

**Status: Implemented.** The 4-pane workbench shell is in place: `MainWindow` hosts the top global action bar (traffic pause/resume, network chaos and virtual clock flyout, scenario presets, telemetry dock toggle, environment reset), a resizable left topology rail with virtualized Exchange and Persona lists including inline on/off switching, the contextual center workspace, and the collapsible telemetry dock. Modal creation dialogs for Exchanges (port leasing, registration strategy, feature flags) and Personas (randomized naming, optional initial Exchange) are wired through the `[DialogFor]` / `IDialogContext` windowing pattern with keyboard accelerators.

---

### Ticket `SIM-005` - Persona & Exchange Contextual Inspectors with All Interactive Tabs & Modals

**Status: Implemented.** The Persona inspector delivers the full interactive surface — conversations with rich chat actions (replies, edits, reactions, tombstones, TTLs, attachments), TOFU inbound request and group invitation moderation, crypto state inspection with SPK rotation and OPK replenishment, and linked-Exchange management — executing strictly through `IPersonaNodeFacade`. The Exchange inspector provides live policy editing, registration moderation, opaque mailbox queue inspection with tamper/duplicate/shuffle chaos actions, and hosted pre-key and group ledger views through `IExchangeNodeFacade` with zero plaintext leakage. Supporting modals for invitations, peer connection, group creation, and Exchange linking complete the persona workflow.

---

### Ticket `SIM-006` - Protocol Telemetry Bottom Dock, Presets, Headless Runner Migration (02-06, 08) & Final Verification Gate

**Status: Implemented.** The collapsible telemetry dock provides a virtualized, filterable live stream of intercepted gRPC and outbox events with a protobuf/hex detail drawer. The four UI scenario presets (1:1 ratchet exchange, multi-Exchange shared mailboxes, offline buffering/recovery, Group V2 epoch rotation) and the headless `--replay` CLI runner both execute over the same facade abstractions, and the six JSON scenarios `02`-`06` and `08` were migrated onto relayed-handshake, facade-driven steps with legacy coordinator paths deleted. Static anti-shortcut gates (zero world-state peeking, zero `IServiceProvider` in ViewModels, zero Avalonia types in ViewModels, zero dispatcher coupling in state services) are enforced as the verification standard.

---

### Ticket `SIM-007` - Group V2 Signal Protocol Alignment: `Percolator.Domain` & Unit Tests

- **Scope**: Update `Percolator.Domain` aggregates, value objects, domain events, and `Percolator.Domain.Tests` to align with Signal's Private Group System (Groups V2) (`source/session-flow.md` §6–§9).
- **Dependencies**: `SIM-006`.
- **Build Note**: Working inside-out from `Percolator.Domain`; downstream projects (`Application`, `Apps.Chat`, `Infrastructure`, `Simulator`) are expected to fail compilation until `SIM-008`–`SIM-010` complete.
- **Compile/Test Scope**: At completion of this ticket, only `Percolator.Domain.Kernel`, `Percolator.Domain`, and `Percolator.Domain.Tests` are required to compile and pass 100%. Every other project in the solution — including `Percolator.Domain.IntegrationTests` — is expected to fail compilation and carries no implication of regression.

#### 1. Concrete Domain Contracts (Zero Ambiguity, Idiomatic `Percolator.Domain` DDD)

> **DDD Invariants**: Zero primitive obsession, zero naked `byte[]`/`Guid`/`uint` parameters where value objects exist (`ChannelId`, `PublicIdentityId`, `DeviceId`, `EpochNumber`, `ZkGroupPublicParams`, `ZkPresentationBytes`, `EncryptedEntriesBlob`, `GroupMasterKey`), and discriminated unions to make illegal states unrepresentable.

1. **`MembershipState` Discriminated Union (`Percolator.Domain/Channels/ValueObjects/MembershipState.cs`, new)**:
   Replaces a flat enum + nullable properties with a closed discriminated union so `InvitedBy` only exists while `Invited`, and `JoinedAtEpoch` only exists while `Active`:
   ```csharp
   public abstract record MembershipState
   {
       private MembershipState() { }

       public sealed record Invited(PublicIdentityId InvitedBy, DateTimeOffset InvitedAtUtc) : MembershipState;
       public sealed record Active(EpochNumber JoinedAtEpoch, DateTimeOffset JoinedAtUtc) : MembershipState;
       public sealed record Declined(DateTimeOffset DeclinedAtUtc) : MembershipState;
       public sealed record Expired(DateTimeOffset ExpiredAtUtc) : MembershipState;
   }
   ```
2. **`ChannelMember` (`Percolator.Domain/Channels/Model/ChannelMember.cs`)**:
   - Properties: `PublicIdentityId Id`, `ChannelRole Role`, `MembershipState State`.
   - Convenience predicate: `public bool IsActive => State is MembershipState.Active;` / `public bool IsInvited => State is MembershipState.Invited;`.
   - Internal state transitions (called only by `GroupChannel`, returning `DomainResult` if current state is invalid): `Activate(EpochNumber epoch, DateTimeOffset activatedAtUtc)`, `MarkDeclined(DateTimeOffset declinedAtUtc)`, `MarkExpired(DateTimeOffset expiredAtUtc)`, `ChangeRole(ChannelRole newRole)`.
3. **`GroupChannel` (`Percolator.Domain/Channels/Model/GroupChannel.cs`)**:
   - Projection: `public IEnumerable<ChannelMember> ActiveMembers => _members.Where(m => m.IsActive);`
   - Projection: `public IEnumerable<ChannelMember> PendingMembers => _members.Where(m => m.IsInvited);`
   - **Genesis**: `GroupChannel.Create(...)` adds the creator with `State = new MembershipState.Active(EpochNumber.Initial, utcNow)`, `Role = ChannelRole.Admin`, and adds any initial invitees directly with `State = new MembershipState.Invited(creatorId, utcNow)` **without** incrementing `CurrentEpoch` (genesis remains at `EpochNumber.Initial` / `Revision = 0`).
   - **Mutations** (every post-genesis structural mutation increments `CurrentEpoch` 1:1 with the Relay `Revision` per `session-flow.md` §6.2):
     - `InviteMember(PublicIdentityId actorId, PublicIdentityId inviteeId, ChannelRole role, IDateTimeProvider timeProvider)` → requires `actorId` is `Active` `Admin`; rejects if `inviteeId` is already `Active` or `Invited`, but allows re-inviting `Declined`/`Expired` members; transitions to `MembershipState.Invited(actorId, utcNow)`, increments `CurrentEpoch`, emits `MemberInvitedEvent(ChannelId, inviteeId, actorId, role, CurrentEpoch, utcNow)`.
     - `PromotePendingMember(PublicIdentityId memberId, IDateTimeProvider timeProvider)` → **self-promotion** (actor is `memberId` itself; no admin required). Requires `memberId` is `Invited`, transitions to `MembershipState.Active(CurrentEpoch.Next(), utcNow)`, increments `CurrentEpoch`, emits `MemberJoinedEvent(ChannelId, memberId, member.Role, CurrentEpoch, utcNow)`.
     - `DeclineInvitation(PublicIdentityId memberId, IDateTimeProvider timeProvider)` → **self-decline**. Requires `memberId` is `Invited`, transitions to `MembershipState.Declined(utcNow)`, increments `CurrentEpoch`, emits `MemberInvitationDeclinedEvent(ChannelId, memberId, CurrentEpoch, utcNow)`.
     - `ExpireInvitation(PublicIdentityId memberId, IDateTimeProvider timeProvider)` → requires `memberId` is `Invited`, transitions to `MembershipState.Expired(utcNow)` (local sweep; no epoch increment).
     - `RemoveMember(PublicIdentityId actorId, PublicIdentityId targetId, IDateTimeProvider timeProvider)` → requires `actorId` is `Active` `Admin` OR self-leave (`actorId == targetId` and `Active`); **must reject removing (or `ChangeRole` demoting) the last `Active` `Admin`**; removes `targetId`, increments `CurrentEpoch`, emits `MemberRemovedEvent`.
     - `RenameGroup(PublicIdentityId actorId, string newTitle, IDateTimeProvider timeProvider)` → requires `actorId` is `Active` `Admin`; updates title, increments `CurrentEpoch`, emits `GroupRenamedEvent`.
   - Remove/replace old unconditional `AddMember` so callers cannot bypass `Invited` → `Active` semantics.
4. **`RelayGroupLedger` (`Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs`)**:
   - Remove `_activeRoutingTokens` / `ActiveRoutingTokens` and all routing-token parameters from `Create`, `Rehydrate`, and `CommitMutation` (adopting Signal's sender-provided transient fan-out per `session-flow.md` §8.3).
   - Keep `CurrentEpoch` (`EpochNumber`), `EncryptedRosterBlob` (`EncryptedEntriesBlob` storing serialized `Group` state containing encrypted `members` + `pendingMembers` + `AccessControl`), and `PublicParams` (`ZkGroupPublicParams`).
   - `CommitMutation(..., ZkPresentationBytes presentation, EncryptedEntriesBlob newRosterBlob, IZkGroupVerifier zkVerifier, ...)` verifies `presentation` via the `IZkGroupVerifier` domain port passed as a method parameter against `PublicParams` and `EncryptedRosterBlob` (authorizing `Active` admins for `AddPending`/`DeleteMember`/`ModifyTitle`, and `PendingMember` self-proofs for `PromotePending`/`DeletePending`), atomically updates `EncryptedRosterBlob`, and increments `CurrentEpoch`.
   - **`GroupCredentials`**: Populate `GroupMasterKey` and `GroupPublicParams` from `CreateGroupCommand` (for creator) or `GroupInvitationDto` (for invitees); remove all `new byte[32]` / `new byte[64]` dummy placeholders.
5. **Sender Key Distribution Tracking (`Percolator.Domain/Security/ValueObjects/SenderKeyChainId.cs` & `Percolator.Domain/Security/Model/SenderKeyDistributionRecord.cs`, new)**:
   - Value object `SenderKeyChainId`: `public readonly record struct SenderKeyChainId(uint Value)` enforcing Signal's 31-bit non-zero chain ID invariant (no naked `uint` in domain signatures).
   - Domain record `SenderKeyDistributionRecord(ChannelId ChannelId, PublicIdentityId RecipientIdentityId, DeviceId RecipientDeviceId, SenderKeyChainId ChainId, DateTimeOffset DistributedAtUtc)` representing `SenderKeySharedWith` (`session-flow.md` §9.2).
   - Repository port (`Percolator.Domain/Security/Ports/ISenderKeyDistributionRepository.cs`, new):
     - `GetDistributedRecipientsAsync(ChannelId channelId, SenderKeyChainId chainId, CancellationToken ct)`
     - `MarkDistributedAsync(SenderKeyDistributionRecord record, CancellationToken ct)`
     - `ClearForChannelAsync(ChannelId channelId, CancellationToken ct)` (called on member removal to trigger lazy rotation).

#### 2. Files to MODIFY
- `Percolator.Domain/Channels/ValueObjects/MembershipState.cs` (new)
- `Percolator.Domain/Channels/Model/ChannelMember.cs`
- `Percolator.Domain/Channels/Model/GroupChannel.cs`
- `Percolator.Domain/Channels/Events/MemberInvitedEvent.cs` (new), `MemberInvitationDeclinedEvent.cs` (new), `MemberJoinedEvent.cs`, `MemberRemovedEvent.cs`
- `Percolator.Domain/Delivery/Hosting/RelayGroupLedger.cs`, `Percolator.Domain/Delivery/Ports/IZkGroupVerifier.cs` (new)
- `Percolator.Domain/Security/ValueObjects/GroupChangeActionsBytes.cs` (new, `[ByteArray]`), `SignedGroupChangeBytes.cs` (new, `[ByteArray]`)
- `Percolator.Domain/Security/ValueObjects/SenderKeyChainId.cs` (new)
- `Percolator.Domain/Security/Model/SenderKeyDistributionRecord.cs` (new), `Percolator.Domain/Security/Ports/ISenderKeyDistributionRepository.cs` (new)
- `Percolator.Domain.Tests/` — unit tests for `MembershipState` transitions, `GroupChannel` lifecycle & `ActiveMembers` projection, `RelayGroupLedger` without routing tokens, and `SenderKeyChainId` / `SenderKeyDistributionRecord`.

#### 3. Acceptance Criteria
- [x] `Percolator.Domain` and `Percolator.Domain.Tests` build and pass 100%.
- [x] `GroupChannel` enforces `Invited` → `Active` / `Declined` / `Expired` transitions and exposes `ActiveMembers` strictly excluding non-active members.
- [x] `RelayGroupLedger` no longer persists `ActiveRoutingTokens` and supports `PendingMember` self-promotion/decline mutations.

#### 4. Implementation Outcome (final API shapes binding on SIM-008+)
- `GroupChannel.CreateGenesis(...)` (name retained instead of `Create`) accepts optional `IEnumerable<PublicIdentityId>? initialInvitees`, added as `Invited` at `EpochNumber.Genesis` **without** epoch increment. `InviteMember` / `PromotePendingMember` / `DeclineInvitation` / `ExpireInvitation` / `RemoveMember` / `ChangeMemberRole` / `RenameGroup` implemented as specified; `AddMember` and `LeaveChannel` are deleted (`RemoveMember` handles both admin eviction and active-member self-leave). `RenameChannel`/`ChannelRenamedEvent` are replaced by `RenameGroup`/`GroupRenamedEvent`.
- `RelayGroupLedger.CommitMutation(EpochNumber baseEpoch, GroupLedgerMutationKind mutationKind, EncryptedEntriesBlob newRosterBlob, ZkPresentationBytes presentation, IZkGroupVerifier zkVerifier, IDateTimeProvider timeProvider)` — the mutation kind is required because the relay is blind and the verifier must enforce the correct proof class. New enum `Percolator.Domain/Delivery/Hosting/GroupLedgerMutationKind.cs`: `AddPending`, `PromotePending`, `DeletePending`, `DeleteMember`, `ModifyTitle`. The ledger no longer enforces `MaxGroupMembers` (impossible when blind); capacity enforcement lives in `GroupChannel.InviteMember`.
- `Percolator.Domain/Delivery/Ports/IZkGroupVerifier.cs` has two methods: `VerifyMutationPresentation` (epoch, presentation, challenge, public params, current roster blob, mutation kind) and `VerifyMemberPresentation` (epoch, presentation, challenge, public params) used by both `VerifyDispatch` and `VerifyReadPresentation`. `IZkProofEngine` remains the client-side generation port.
- `GroupCredentials` constructor/`CreateGenesis` now require `ZkGroupPublicParams`.
- `SenderKeyChainId` validates in its constructor (throws `ArgumentOutOfRangeException` for 0 or > 0x7FFFFFFF). `GetDistributedRecipientsAsync` returns `Task<IReadOnlyCollection<SenderKeyDistributionRecord>>`.

---

### Ticket `SIM-008` - Group V2 Signal Protocol Alignment: `Percolator.Application`, `Percolator.Apps.Chat` & Unit Tests

- **Scope**: Implement Signal-aligned Group V2 application services, lazy Sender Key distribution, on-demand pairwise session establishment, `GroupLifecycleService` extraction, and ingress handler cleanup across `Percolator.Application`, `Percolator.Apps.Chat`, and their unit test projects.
- **Dependencies**: `SIM-007`.
- **Build Note**: `Percolator.Infrastructure` and `Percolator.Simulator` are expected to fail compilation until `SIM-009`–`SIM-010` implement the updated ports.
- **Compile/Test Scope**: At completion of this ticket, the required-green projects are exactly: `Percolator.Domain`, `Percolator.Domain.Tests`, `Percolator.Application`, `Percolator.Application.Tests`, `Percolator.Apps.Chat`, and `Percolator.Apps.Chat.Tests` (plus their transitive dependencies such as `Percolator.Domain.Kernel` and `Percolator.PluginSdk`). **No infrastructure or downstream project is expected to compile** — this explicitly includes `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests`, `Percolator.Simulator`, `Percolator.Desktop`, `Percolator.ApplicationIntegrationTests`, and `Percolator.Domain.IntegrationTests`. Their compile failures at this stage are expected breakage from SIM-007/008 API changes, not regressions; each is assigned to a later ticket (`Percolator.Domain.IntegrationTests` → `SIM-009`, since its scenarios exercise the relay ledger end-to-end through the infrastructure-implemented verifier ports).

#### 1. Concrete Application & Chat Contracts

##### A. Consent-Gated Inbound SKDM & Lazy Distribution (`Percolator.Application`)
- **Location**: `Percolator.Application/Services/GroupKeyDistributionService.cs` & `Percolator.Application/Ports/IGroupKeyDistributionService.cs`.
- **Consent Gate in `ProcessInboundDistributionAsync`**:
  1. Load `GroupChannel` by `channelId`.
  2. Verify local node (`context.RecipientIdentityId`) is in `group.ActiveMembers` AND `context.SenderIdentityId` is in `group.ActiveMembers`.
  3. If either check fails, return `DomainResult.Failure("Unauthorized or unaccepted group")` and **do not** save a `GroupReceiverSession`.
- **Lazy Distribution Method (`EnsureSenderKeyDistributedAsync(GroupChannel group, PublicIdentityId senderId, CancellationToken ct)`)**:
  1. Load or create local `GroupSenderSession` for `(group.Id, senderId)`.
  2. Query `ISenderKeyDistributionRepository.GetDistributedRecipientsAsync(group.Id, session.KeyId, ct)`.
  3. Diff `group.ActiveMembers` (excluding `senderId`) against already-distributed recipients.
  4. For each missing active member:
     - **On-Demand Pairwise Session (`session-flow.md` §8.1)**: If no 1:1 Double Ratchet session exists with that member, fetch their hosted pre-key bundle via `IPreKeyBundleProvider` (using the group's linked `RelayEndpoint` and the member's `UAK` derived from their decrypted `ProfileKey` in the group roster) and establish a PQXDH session on-demand (no contact-approval ceremony required).
     - Export SKDM at the **current `session.Iteration`** (enforcing Signal join secrecy) and send via `IPayloadSender.SendPayloadAsync`.
     - Call `ISenderKeyDistributionRepository.MarkDistributedAsync(...)`.
- **Lazy Rotation on Removal (`InvalidateSenderKeyAsync(ChannelId channelId, PublicIdentityId senderId, CancellationToken ct)`)**:
  - Delete local `GroupSenderSession` for `(channelId, senderId)` and call `ISenderKeyDistributionRepository.ClearForChannelAsync(channelId, ct)`. Next outbound group message automatically generates a fresh `ChainId` + `ChainKey` + signing keypair and distributes to remaining `ActiveMembers` only.
- **Outbound Group Fan-Out (`Percolator.Application/Egress/`)**:
  - Call `EnsureSenderKeyDistributedAsync` before encrypting each outbound group message.
  - Pass explicit `group.ActiveMembers` routing tokens per dispatch (transient fan-out; never include `Invited`/`Declined`/`Expired` members).

##### B. Shared Group Lifecycle Orchestration — Strict Hexagonal Split (`Percolator.Application` + `Percolator.Apps.Chat`)
- **Driven Port (`Percolator.Application/Ports/IAnonymousGroupRelayClient.cs`, new)**:
  Owned by `Percolator.Application` (core transport port layer, alongside `IPayloadSender` and `IGroupKeyDistributionService`), **not** `Percolator.Apps.Chat`. Uses domain value objects exclusively (zero protobuf types, zero naked `byte[]`/`Guid`):
  ```csharp
  public sealed record CreateGroupRelayRequest(ChannelId ChannelId, ZkGroupPublicParams PublicParams, ZkPresentationBytes AuthPresentation, EncryptedEntriesBlob InitialStateBlob);
  public sealed record ApplyGroupChangeRelayRequest(ChannelId ChannelId, EpochNumber ExpectedRevision, ZkPresentationBytes AuthPresentation, EncryptedEntriesBlob NewStateBlob, GroupChangeActionsBytes ChangeActions);
  public sealed record GroupChangeRelayResult(EpochNumber NewRevision, SignedGroupChangeBytes SignedGroupChange);
  public sealed record GroupStateRelaySnapshot(EpochNumber Revision, ZkGroupPublicParams PublicParams, EncryptedEntriesBlob EncryptedStateBlob);

  public interface IAnonymousGroupRelayClient
  {
      Task<DomainResult<EpochNumber>> CreateGroupAsync(CreateGroupRelayRequest request, CancellationToken ct);
      Task<DomainResult<GroupChangeRelayResult>> ApplyGroupChangeAsync(ApplyGroupChangeRelayRequest request, CancellationToken ct);
      Task<DomainResult<GroupStateRelaySnapshot>> FetchGroupStateAsync(ChannelId channelId, ZkPresentationBytes authPresentation, CancellationToken ct);
  }
  ```
- **Driving Port (`Percolator.Apps.Chat/Features/Groups/IGroupLifecycleService.cs`, new)** + **Command Records (`GroupCommands.cs`, new)**:
  Follows `Percolator.Apps.Chat`'s established command-record + interface pattern (`IChatService` + `SendMessageCommand` / `IntroductionCommands.cs`). Strict CQRS: write/command orchestration only (all read queries stay on `IConversationListQueryService` / `IGroupInvitationQueryService`).
  ```csharp
  public sealed record CreateGroupCommand(PublicIdentityId CreatorId, string Title, RelayEndpoint Relay, IReadOnlyList<PublicIdentityId> Invitees);
  public sealed record AcceptGroupInvitationCommand(InvitationId InvitationId, PublicIdentityId AccepterId);
  public sealed record DeclineGroupInvitationCommand(InvitationId InvitationId, PublicIdentityId DeclinerId);
  public sealed record EvictGroupMemberCommand(ChannelId ChannelId, PublicIdentityId ActorId, PublicIdentityId TargetMemberId);
  public sealed record RenameGroupCommand(ChannelId ChannelId, PublicIdentityId ActorId, string NewTitle);
  public sealed record ApplyInboundGroupChangeCommand(ChannelId ChannelId, PublicIdentityId LocalMemberId, SignedGroupChangeBytes SignedGroupChange);
  ```
  - **`GroupInvitationDto` & `PendingGroupInvitation` Additions**: Add `GroupMasterKey`, `ZkGroupPublicParams`, and `EpochNumber Revision` so the invitee can decrypt group state and self-promote without contacting the inviter.
  - **`EPOCH_CONFLICT` Retry & `GroupChange` Fan-Out**: If `ApplyGroupChangeAsync` fails with `EPOCH_CONFLICT`, call `FetchGroupStateAsync`, decrypt with `GroupSecretParams`, reconcile local `GroupChannel`, and retry at `Revision + 1`. Fan out `SignedGroupChangeBytes` to `ActiveMembers` via `IPayloadSender` using `ChatPayloadType.GroupChange`.
  - `CreateGroupAsync(CreateGroupCommand command, CancellationToken ct)`:
    1. Request `GroupMasterKey`, `GroupSecretParams`, and `GroupPublicParams` generation/derivation from the `Percolator.Application` / `Percolator.Domain` ZKGroup crypto port (never inline raw key derivation in `Apps.Chat`).
    2. Create `GroupChannel` via `GroupChannel.CreateGenesis(..., initialInvitees: command.Invitees)` — invitees are part of the genesis roster (`Invited`) so local epoch stays 0, matching relay `Revision = 0`. Do **not** call `InviteMember` per invitee at creation (that would increment the epoch per invitee and break the 1:1 epoch/revision invariant); `InviteMember` is only for post-genesis invitations.
    3. Call `IAnonymousGroupRelayClient.CreateGroupAsync` (`Revision = 0`, encrypted `members` + `pendingMembers`).
    4. Persist `GroupChannel`, drain `DomainEvents`, and send `GroupInvitationMessage` (`GroupMasterKey`, `GroupPublicParams`, `Revision`, Relay info) over 1:1 to each invitee. **Zero SKDMs sent.**
  - `AcceptGroupInvitationAsync(AcceptGroupInvitationCommand command, CancellationToken ct)` (**Invitee Self-Promotion**, `session-flow.md` §7.2):
    1. Load `PendingGroupInvitation` (contains `GroupMasterKey`, `ZkGroupPublicParams`, Relay info) without mutating its status yet.
    2. Call `IAnonymousGroupRelayClient.FetchGroupStateAsync` with invitee's `ZkPresentationBytes`.
    3. Call `IAnonymousGroupRelayClient.ApplyGroupChangeAsync` with `PromotePendingMemberAction` (works even if inviter is offline).
    4. **Only after Relay commit succeeds**: mark `PendingGroupInvitation` accepted, persist local `GroupChannel` (reconciled from decrypted state with self `Active`), drain `DomainEvents`, and fan out `SignedGroupChangeBytes` to `ActiveMembers`. **Zero proactive SKDM flood.**
  - `DeclineGroupInvitationAsync(DeclineGroupInvitationCommand command, CancellationToken ct)` (`session-flow.md` §7.3):
    1. Call `IAnonymousGroupRelayClient.ApplyGroupChangeAsync` with `DeletePendingMemberAction`.
    2. **Only after Relay commit succeeds**: mark `PendingGroupInvitation` declined and purge any `UnknownGroupMessageRecord`s for `ChannelId`.
  - `EvictGroupMemberAsync(EvictGroupMemberCommand command, CancellationToken ct)` (`session-flow.md` §7.4):
    1. Load `GroupChannel`, validate `group.RemoveMember(...)` (including last-admin guard), and call `IAnonymousGroupRelayClient.ApplyGroupChangeAsync` with `DeleteMemberAction`.
    2. **Only after Relay commit succeeds**: persist `GroupChannel`, drain `DomainEvents` → call `IGroupKeyDistributionService.InvalidateSenderKeyAsync(...)` and fan out `SignedGroupChangeBytes` to remaining `ActiveMembers`.
  - `ApplyInboundGroupChangeAsync(ApplyInboundGroupChangeCommand command, CancellationToken ct)`:
    - Verify relay signature, reconcile local `GroupChannel` (or fetch state if revision gap), and if a member was removed, call `InvalidateSenderKeyAsync`.
    - **Implementation outcome (SIM-008)**: the signed change is treated as a *hint/trigger* only — no relay-signature verification is performed on it. Reconciliation always refetches relay truth directly with the local member's own ZK read presentation, so a forged `GroupChange` payload cannot inject false roster state (worst case: a needless fetch). Sender-key invalidation is scoped by parsing the mutation kind from the signed change. If cryptographic verification of the signed change is later desired, it belongs to the relay-signature verification infrastructure in SIM-009+.
  - **Retry-loop discipline (implementation outcome, binding on all lifecycle mutations)**: `EPOCH_CONFLICT` retry loops in `GroupLifecycleService` must **reload the committed `GroupChannel` from `IChannelRepository` on every attempt** and must reconcile by rebasing a freshly loaded committed instance (never reuse an aggregate instance that a failed attempt already mutated — tentative mutations advance `CurrentEpoch` and pollute `DomainEvents`, corrupting both the revision gate and the rebase rollback guard). `GroupChannel.Rebase` gained an optional `title` parameter so reconciliation restores the relay-truth title as well as roster/epoch. Repositories must therefore return instances that reflect only persisted state (production repositories rehydrate; test doubles must deep-copy on save/load).
  - `ExpireStaleInvitationsAsync(CancellationToken ct)`:
    - Pure application-layer sweep (no `BackgroundService` / hosting dependency in `Apps.Chat`) transitioning `Invited` members past the 7-day TTL to `Expired`; invoked by a thin worker in `Percolator.Infrastructure` (`SIM-009`, matching `UnknownGroupMessageCachePruner`).
  - **Zero-cleartext-PII actions document (implementation outcome, binding on SIM-009)**: `GroupChangeActionsCodec.ActionsDocument` carries ONLY `MutationKind` + `BaseRevision` — relay bookkeeping. Plaintext `TargetMemberId`/`Role`/`NewTitle` were removed entirely (nothing consumed them; membership/title truth is reconciled exclusively from the encrypted roster blob). SIM-009's `anonymous_group.proto` must not reintroduce plaintext member identities or titles in change actions.
  - **Pairwise/group egress split (implementation outcome)**: `IPairwisePayloadSender` (PluginSdk) is the narrow 1:1 send port implemented by `PairwisePayloadSender` (padding, direct-ratchet encryption, route resolution, outbox persistence). `OutboundEgressPipeline` delegates all recipient-targeted contexts to it and owns only the group broadcast path; `GroupKeyDistributionService` depends solely on `IPairwisePayloadSender`. There is no `Lazy<T>` cycle anywhere in egress construction — SIM-009 DI registrations must preserve this shape.

##### C. Ingress Handler Cleanup & Pre-Join History Semantics (`Percolator.Apps.Chat`)
- **Location**: `Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs`.
- **Delete Aggregate Forgery**: Remove inline `DirectChannel.Create` on `ProfileCapability` receipt (`ChatPayloadHandler.cs:196-211`). Reject or cache unknown-channel profile capabilities.
- **Pure Translation**: Slim group invitation / group change / system notice ingress handlers to validate + deserialize + dispatch commands to `IGroupLifecycleService`. Zero cascade orchestration in ingress.
- **No Pre-Join History Replay (`session-flow.md` §8.4)**: Remove replay-on-accept of pre-acceptance messages from `IUnknownGroupMessageCacheRepository` / `GroupInvitationService`. Retain `UnknownGroupMessageCache` strictly as a bounded FIFO ring buffer with TTL for ordering races where a group message arrives just before an SKDM.

#### 2. Files to MODIFY
- `Percolator.Application/Ports/IGroupKeyDistributionService.cs`
- `Percolator.Application/Ports/IAnonymousGroupRelayClient.cs` (new)
- `Percolator.Application/Services/GroupKeyDistributionService.cs`
- `Percolator.Application/Egress/` (lazy SKDM call before group send; transient `ActiveMembers` fan-out; on-demand pairwise session for group co-members)
- `Percolator.Apps.Chat/Features/Groups/IGroupLifecycleService.cs` (new), `GroupCommands.cs` (new), `GroupLifecycleService.cs` (new)
- `Percolator.Apps.Chat/Features/GroupInvitations/GroupInvitationService.cs` (remove pre-join replay)
- `Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs`
- `Percolator.Application.Tests/` & `Percolator.Apps.Chat.Tests/` — unit tests for consent-gated SKDM, lazy distribution, self-promotion/decline, lazy rotation on eviction, no pre-join replay, and removal of `DirectChannel.Create` forgery.

#### 3. Acceptance Criteria
- [x] `Percolator.Application`, `Percolator.Apps.Chat`, and their unit test projects build and pass 100%. (Application.Tests 209/209, Apps.Chat.Tests 147/147)
- [x] Zero Sender Keys are distributed before acceptance; inbound SKDMs for non-active groups are rejected.
- [x] Invitee acceptance self-promotes via `IAnonymousGroupRelayClient` without requiring the inviter to be online.
- [x] Zero inline `DirectChannel.Create` forgery or cascade orchestration remains in `ChatPayloadHandler`.

---

### Ticket `SIM-009` - Group V2 Signal Protocol Alignment: `Percolator.Infrastructure` & Unit Tests

- **Scope**: Update SQLite persistence entities/repositories, `PercolatorDbContext` model configuration, gRPC contracts (`anonymous_group.proto`), `AnonymousGroupRelayEndpoint`, `GrpcAnonymousGroupRelayClient`, and the invitation-expiry background worker in `Percolator.Infrastructure`.
- **Dependencies**: `SIM-008`.
- **Database Note**: **No EF Core migration required**—the SQLite DB file will be deleted by the user before execution.
- **Compile/Test Scope**: At completion of this ticket, everything from `SIM-008`'s scope plus `Percolator.Infrastructure` and `Percolator.Infrastructure.Tests` are required to compile and pass 100%. This ticket also owns repairing `Percolator.Domain.IntegrationTests` (broken since `SIM-007`; its scenarios exercise the relay ledger through the verifier ports this ticket implements), which must compile and pass 100% here. Still explicitly **not** expected to compile: `Percolator.Simulator`, `Percolator.Simulator.Tests`, `Percolator.Desktop*`, `Percolator.ApplicationIntegrationTests`, `Percolator.Web` (assigned to `SIM-010`/`SIM-011`).

#### 1. Concrete Infrastructure Contracts (EF Core & SQLite Conventions)
> **Conventions**: Entities use `Guid` for `ChannelId`/`PublicIdentityId`, `uint` for `DeviceId`/`Epoch`/`ChainId`, `DateTimeOffset` for timestamps; repositories use `Sqlite*Repository`; `PercolatorDbContext.OnModelCreating` configures snake_case table names (`chat_*`, `vault_*`, `relay_*`) and index names (`ix_*`).

1. **SQLite Persistence**:
   - **`ChatChannelMemberEntity`** (`Persistence/Entities/ChannelEntities.cs`, table `chat_channel_members`) & **`SqliteChannelRepository`**:
     - Add `int MembershipStatus` (`0 = Active`, `1 = Invited`, `2 = Declined`, `3 = Expired`), `Guid? InvitedByIdentityId`, `uint? JoinedAtEpoch`, and `DateTimeOffset? StateChangedAtUtc`.
     - Map cleanly to/from the `MembershipState` discriminated union in `SqliteChannelRepository`.
   - **`VaultSenderKeyDistributionEntity`** (new, table `vault_sender_key_distributions`) & **`SqliteSenderKeyDistributionRepository`** (new, implements `ISenderKeyDistributionRepository`):
     - Columns: `Guid ChannelId`, `Guid RecipientIdentityId`, `uint RecipientDeviceId`, `uint ChainId`, `DateTimeOffset DistributedAtUtc`.
     - Composite PK in `PercolatorDbContext`: `entity.HasKey(e => new { e.ChannelId, e.RecipientIdentityId, e.RecipientDeviceId });` + index `ix_vault_sender_key_dist_channel_chain` on `(ChannelId, ChainId)`.
     - `MarkDistributedAsync` must perform an **upsert** (updating `ChainId` and `DistributedAtUtc` if the composite key already exists) to prevent PK violations on key rotation.
   - **Relay Group Ledger Persistence (`SqliteRelayLedgerRepository.cs` / `RelayGroupLedgerEntity`)**:
     - Remove `ActiveRoutingTokens` persistence; store `ConversationId` (`Guid`), `Epoch` (`uint`), `GroupPublicParams` (`byte[]`), and `EncryptedStateBlob` (`byte[]`).
2. **Relay gRPC Contract & Endpoint (`anonymous_group.proto`, `AnonymousGroupRelayEndpoint.cs`)**:
   - Remove `initial_routing_tokens` / `new_routing_tokens` from `CreateGroupRequest` and `CommitRosterMutationRequest`.
   - Keep RPC `CommitRosterMutation` (or alias `ApplyGroupChange`) supporting `AddPendingMember`, `PromotePendingMember`, `DeletePendingMember`, `DeleteMember`, and `ModifyTitle`, checking `ExpectedRevision == CurrentEpoch` atomically and returning `EPOCH_CONFLICT` on mismatch or `CommitRosterMutationResponse` with `uint32 new_revision`, `bytes change_actions`, and `bytes server_signature` on success.
   - Map the RPC mutation action onto domain `GroupLedgerMutationKind` (`AddPendingMember`→`AddPending`, `PromotePendingMember`→`PromotePending`, `DeletePendingMember`→`DeletePending`, `DeleteMember`→`DeleteMember`, `ModifyTitle`→`ModifyTitle`) and pass it to `RelayGroupLedger.CommitMutation` along with an `IZkGroupVerifier` implementation; the same verifier implementation serves `VerifyDispatch`/`VerifyReadPresentation` (`VerifyMemberPresentation`). The endpoint itself never inspects or persists roster contents or routing tokens.
   - Update `DispatchGroupMessageRequest` to accept sender-provided `repeated bytes target_routing_tokens` (enqueued into each target mailbox and immediately discarded from memory).
   - **SIM-008 outcome affecting this step**: `OutboundEgressPipeline` currently resolves `ActiveMembers` routing tokens at *enqueue* time and embeds them in `DeliveryRoute.GroupTargetTokens`, which is persisted inside the `OutboxJob`. This violates the transient-token requirement (tokens at rest in the outbox). SIM-009 must move fan-out token resolution to *drain* time (re-enumerating `ActiveMembers` and resolving mailbox routing when the outbox job is dispatched) and drop token persistence from the outbox schema/entity.
3. **`IAnonymousGroupRelayClient`, Protobuf Wire Codecs & Background Worker**:
   - **Zero `System.Text.Json` / Zero Cleartext PII on Relay Wire**: Implement Protobuf serialization (`ProtobufGroupStateSerializer` / `anonymous_group.proto`) for `GroupState`, `GroupChangeActions`, and `GroupChange` in `Percolator.Infrastructure` (replacing `SIM-008`'s temporary JSON codecs and `"Active"`/`"Invited"` magic strings). Member IDs (`user_id_ciphertext`) and titles (`modify_title_ciphertext`) **must** be encrypted under `GroupSecretParams` before leaving the client—never transmit plaintext `Guid` or `string` titles to the blind Relay.
   - Implement `GrpcAnonymousGroupRelayClient : IAnonymousGroupRelayClient` in `Percolator.Infrastructure/Transport/` and register in DI (zero `Lazy<T>` cycle workarounds).
   - Add `Percolator.Infrastructure/Transport/Workers/GroupInvitationExpiryWorker.cs` (matching `UnknownGroupMessageCachePruner.cs`) invoking `IGroupLifecycleService.ExpireStaleInvitationsAsync`.

#### 2. Files to MODIFY
- `Percolator.Infrastructure/Persistence/PercolatorDbContext.cs`
- `Percolator.Infrastructure/Persistence/Entities/ChannelEntities.cs` (`ChatChannelMemberEntity`)
- `Percolator.Infrastructure/Persistence/Repositories/SqliteChannelRepository.cs`
- `Percolator.Infrastructure/Persistence/Entities/VaultSenderKeyDistributionEntity.cs` (new)
- `Percolator.Infrastructure/Persistence/Repositories/SqliteSenderKeyDistributionRepository.cs` (new)
- `Percolator.Infrastructure/Persistence/Repositories/SqliteRelayLedgerRepository.cs` (relay group ledger entity/repo)
- `Percolator.Infrastructure/Protos/anonymous_group.proto`
- `Percolator.Infrastructure/Transport/Endpoints/AnonymousGroupRelayEndpoint.cs`
- `Percolator.Infrastructure/Transport/GrpcAnonymousGroupRelayClient.cs` (new) + DI registration
- `Percolator.Infrastructure/Transport/Workers/GroupInvitationExpiryWorker.cs` (new)
- `Percolator.Infrastructure.Tests/` — unit tests for updated repositories and relay endpoint authorization/transient fan-out.

#### 3. Acceptance Criteria
- [ ] `Percolator.Infrastructure` and `Percolator.Infrastructure.Tests` build and pass 100%.
- [ ] Relay endpoint authorizes `PendingMember` self-promotion/decline and performs transient fan-out without persisting routing tables.
- [ ] Unit tests cover only infrastructure contracts (SQLite upsert/round-trip, relay `EPOCH_CONFLICT`, authorization, transient fan-out)—no duplicated domain value-object invariant assertions.

---

### Ticket `SIM-009A` - Infrastructure Self-Audit & Protocol Wire Gate

- **Scope**: Mandatory AI self-audit before starting `SIM-010`. Verify `Percolator.Infrastructure` and `Percolator.Application` wire contracts, persistence, DI, and repo hygiene.
- **Dependencies**: `SIM-009`.
- **Self-Audit Checklist (Must Pass 100% Before Proceeding)**:
  1. **Zero Cleartext PII on Relay Wire**: Inspect `anonymous_group.proto`, `AnonymousGroupRelayEndpoint.cs`, and `GrpcAnonymousGroupRelayClient.cs`—confirm zero plaintext `Guid`/`PublicIdentityId`, zero plaintext group titles, and zero `System.Text.Json` / magic-string `"Active"`/`"Invited"` codecs on the relay wire.
  2. **Transient Fan-Out Verified**: Confirm `OutboxJob` / SQLite outbox tables persist zero `GroupTargetTokens`, and `RelayGroupLedgerEntity` persists zero `ActiveRoutingTokens`.
  3. **Upsert & Atomic Revision**: Confirm `SqliteSenderKeyDistributionRepository.MarkDistributedAsync` upserts (no PK collision on key rotation) and `CommitRosterMutation` checks `ExpectedRevision == CurrentEpoch` atomically.
  4. **Zero `Lazy<T>` DI Cycle Hacks**: Run `git grep "Lazy<" -- source/Percolator.Infrastructure source/Percolator.Application` and confirm zero new circular-dependency workarounds.
  5. **Repo Hygiene**: Run `git status` and confirm zero 0-byte, `.new`, `.bak`, or orphaned duplicate files.

---

### Ticket `SIM-010` - Simulator Group V2 Integration & Group Scenario Fidelity

- **Scope**: Wire `Percolator.Simulator` to the shared `IGroupLifecycleService` driving port (`SIM-008`) and `GrpcAnonymousGroupRelayClient` (`SIM-009`), delete all cut-off group orchestration dead code from `PersonaNodeFacade`, update group UI/presets, and implement real network-verified group scenario steps and assertions.
- **Dependencies**: `SIM-009A`.
- **Compile/Test Scope**: At completion of this ticket, everything from `SIM-009`'s scope plus `Percolator.Simulator` and `Percolator.Simulator.Tests` are required to compile and pass 100%. `Percolator.Desktop*` projects must also compile (the shared application-layer API surface is stable by this point) unless a step explicitly defers a Desktop concern to `SIM-011`. Not yet required: `Percolator.ApplicationIntegrationTests` end-to-end passes and the full-solution `dotnet test` gate — both are owned by `SIM-011`.

#### 1. Simulator Group Requirements (Zero Memory Peeking, Real Network Only)
> **Anti-Shortcut Invariant**: Every simulated peer interacts strictly through its own scoped `IServiceProvider` and local SQLite DB, communicating exclusively over localhost TLS 1.3 gRPC. Zero cross-persona memory peeking, zero direct DB sharing, and zero in-process network bypasses.

1. **Thin Facade Adapter & Dead Code Deletion (`PersonaNodeFacade.cs`)**:
   - Degrade `CreateGroupAsync`, `AcceptGroupInviteAsync`, `DeclineGroupInviteAsync`, `EvictGroupMemberAsync`, and `RenameGroupAsync` to thin adapters resolving **`IGroupLifecycleService`** from the persona's own `IServiceProvider`, dispatching the corresponding command record (`CreateGroupCommand`, `AcceptGroupInvitationCommand`, `DeclineGroupInvitationCommand`, `EvictGroupMemberCommand`, `RenameGroupCommand`), mapping errors, and publishing simulator UI events.
   - **Delete Dead Code**: Remove all cut-off group orchestration from `PersonaNodeFacade.cs` and any orphaned simulator helpers:
     - Direct `AnonymousGroupRelayServiceClient` / `GrpcChannel` construction for group RPCs.
     - Manual `CreateGroupRequest`, `CommitRosterMutationRequest`, and `FetchGroupStateRequest` assembly.
     - Creation-time `IGroupKeyDistributionService.DistributeSenderKeyAsync` loops and manual `ActiveRoutingTokens` wiring.
     - Any obsolete simulator-only group credential/epoch helper methods superseded by `GroupLifecycleService`.
2. **UI Scenario Preset (`SimulatorPresetRunner.cs`)**:
   - Update `RunGroupV2EpochRotationAsync` so Bob and Charlie accept their group invitations via `AcceptGroupInviteAsync` (executing real self-promotion over gRPC to the Relay) before group messages are broadcast.
3. **Group Scenario Steps & Real Assertions (`ScenarioRunnerService.cs`)**:
   - Implement `DeclineGroupInviteStep` and `RenameGroupStep` via `IPersonaNodeFacade` (replacing silent `Task.Delay(100)` no-ops).
   - Implement `AssertGroupEpochAssertion`: poll each target persona's own local CQRS query / `IChannelRepository` and the relay's own `IExchangeNodeFacade` for matching `EpochNumber`; throw `ScenarioAssertionException` on mismatch or timeout.
   - Implement `AssertMemberCannotDecryptAssertion`: wait for active recipients to receive the message (or for the excluded peer's mailbox drain to complete), then verify via the target persona's own local message query service that zero plaintext messages from the forbidden window exist in their timeline—covering (a) declining invitees vs. group ciphertext, (b) new joiners vs. pre-join ciphertext (Signal join secrecy), and (c) evicted members vs. post-eviction ciphertext (forward secrecy).
4. **Inviter Visibility (CQRS Read Model)**:
   - Surface per-member `MembershipState` (`Invited` / `Active` / `Declined` / `Expired`) in `PersonaConversationsTabView` via a dedicated `IGroupMemberQueryService` / `GetGroupMembersAsync(ChannelId)` read query (never bloating `IConversationListQueryService` / `ConversationSummaryReadModel` and never querying across personas).

#### 2. Files to MODIFY
- `Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs` (thin adapters + dead code deletion)
- `Percolator.Simulator/Features/Scenarios/Presets/SimulatorPresetRunner.cs`
- `Percolator.Simulator/Features/Scenarios/ScenarioRunnerService.cs` (group steps & assertions)
- `Percolator.Simulator/Features/PersonaInspector/` (member `MembershipState` display)
- `Percolator.Simulator.Tests/` — group lifecycle & scenario verification.

#### 3. Acceptance Criteria
- [ ] `PersonaNodeFacade` contains zero group-protocol orchestration and zero dead gRPC/key-distribution code; all group operations dispatch `GroupCommands` to `IGroupLifecycleService`.
- [ ] Zero cross-persona memory peeking or network bypasses exist in group steps or assertions.
- [ ] Zero sender-key distribution or relay fan-out occurs before acceptance; declining invitees, new joiners (for pre-join messages), and evicted members (for post-eviction messages) cannot decrypt (`AssertMemberCannotDecryptAssertion`).
- [ ] Group V2 preset and group JSON scenarios pass over real localhost TLS 1.3 gRPC with non-stubbed assertions.

---

### Ticket `SIM-010A` - Simulator Group V2 Self-Audit & Anti-Peeking Gate

- **Scope**: Mandatory AI self-audit before starting `SIM-011`. Verify Simulator group integration has zero dead code, zero RAM peeking, and non-flaky assertions.
- **Dependencies**: `SIM-010`.
- **Self-Audit Checklist (Must Pass 100% Before Proceeding)**:
  1. **Zero Dead Group Code in `PersonaNodeFacade`**: Confirm `PersonaNodeFacade.cs` has zero direct `AnonymousGroupRelayServiceClient` calls, zero manual `CreateGroupRequest`/`CommitRosterMutationRequest` construction, and zero creation-time `DistributeSenderKeyAsync` loops.
  2. **CQRS Separation**: Confirm per-member `MembershipState` is loaded via `IGroupMemberQueryService` / `GetGroupMembersAsync(ChannelId)` and not stuffed into `ConversationSummaryReadModel`.
  3. **No False-Pass Assertions**: Confirm `AssertMemberCannotDecryptAssertion` waits for active-recipient delivery or excluded-peer mailbox drain before asserting zero plaintext messages.
  4. **Zero `WorldState` / Cross-Persona Peeking & Repo Hygiene**: Run `git grep "WorldState\|_worldState" -- source/Percolator.Simulator` (0 matches) and verify `git status` has zero 0-byte or stray files.

---

### Ticket `SIM-011` - Core DDD Cleanup: `IntroductionConsentId` Value Object (`Domain` → `Apps.Chat` → `Infrastructure`)

- **Scope**: Eliminate naked `string RequestId` / `Guid consentId` primitive obsession in the peer introduction subsystem across `Percolator.Domain`, `Percolator.Apps.Chat`, and `Percolator.Infrastructure` before wiring introductions into `Percolator.Simulator` (`SIM-012`).
- **Dependencies**: `SIM-010A`.
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Domain`, `Percolator.Domain.Tests`, `Percolator.Application`, `Percolator.Apps.Chat`, `Percolator.Apps.Chat.Tests`, `Percolator.Infrastructure`, `Percolator.Infrastructure.Tests` (must compile and pass 100%). **Do NOT modify** `Percolator.Desktop*`, `Percolator.Simulator*`, `Percolator.ApplicationIntegrationTests`, or `Percolator.Web` in this ticket.

#### 1. Concrete Inside-Out Changes
1. **`Percolator.Domain`**:
   - Create `Percolator.Domain/Identities/ValueObjects/IntroductionConsentId.cs` using `[GuidId] public readonly partial record struct IntroductionConsentId;`.
2. **`Percolator.Apps.Chat`**:
   - Replace `string RequestId` with `IntroductionConsentId` in `PeerIntroductionConsent.cs`, `IntroductionCommands.cs` (`RespondToIntroductionConsentCommand`, `ForwardIntroductionCardCommand`, `AcceptPeerIntroductionCardCommand`), `IntroductionEvents.cs`, `IPeerIntroductionConsentRepository.cs`, `IChatService.cs` (`RequestIntroductionConsentAsync` returns `ValueTask<DomainResult<IntroductionConsentId>>`), and `ChatService.cs`.
   - Keep DTO wire fields (`IntroductionConsentRequestDto`, `IntroductionConsentResponseDto`, `PeerIntroductionCardDto`) serializing via `IntroductionConsentId` (or `Guid` / `ToByteArray()` at the serialization boundary).
3. **`Percolator.Infrastructure`**:
   - Change `PeerIntroductionConsentEntity.RequestId` (`Persistence/Entities/ChatEntities.cs:103`) from `string` to `Guid` (matching `ChannelId`), and update `SqlPeerIntroductionConsentRepository.cs` to map `IntroductionConsentId.Value` / `new IntroductionConsentId(entity.RequestId)` (zero EF migration needed; DB file is reset on run).

#### 2. Acceptance Criteria
- [ ] `IntroductionConsentId` is a `[GuidId]` domain value object.
- [ ] Zero naked `string RequestId` or `Guid consentId` remain on `IChatService`, `IntroductionCommands`, `PeerIntroductionConsent`, or `IPeerIntroductionConsentRepository`.
- [ ] **Minimal, High-Value Tests Only**: Update existing introduction and SQLite repository tests (`ChatIntroductionTests`, `SqlPeerIntroductionConsentRepository` tests) to use `IntroductionConsentId`; do **not** add redundant unit tests for `[GuidId]` source-generated boilerplate.
- [ ] `Percolator.Domain.Tests`, `Percolator.Apps.Chat.Tests`, and `Percolator.Infrastructure.Tests` pass 100%.

---

### Ticket `SIM-011A` - Core DDD Cleanup Self-Audit Gate

- **Scope**: Mandatory AI self-audit before starting `SIM-012`.
- **Dependencies**: `SIM-011`.
- **Self-Audit Checklist (Must Pass 100% Before Proceeding)**:
  1. **Zero Primitive Obsession**: Confirm `IntroductionCommands.cs`, `IChatService.cs`, and `IPeerIntroductionConsentRepository.cs` use `IntroductionConsentId` with zero naked `string RequestId` or `Guid`.
  2. **Repo Hygiene**: Run `git status` and confirm zero 0-byte, `.new`, `.bak`, or orphaned duplicate files.

---

### Ticket `SIM-012` - Simulator Facade, ReadModels & Core Cleanup

- **Scope**: Upgrade simulator ReadModels (`NodeModels.cs`) and `PersonaNodeFacade.cs` to remove all non-file-transfer stubs, manual crypto instantiations, and redundant side-channel dispatches.
- **Dependencies**: `SIM-011A`.
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Simulator`, `Percolator.Simulator.Tests`, `Percolator.Apps.Chat` (delete orphaned `GroupInvitationService.SendInvitationAsync`), and `Percolator.Apps.Chat.Tests` (delete its 2 dead-code tests). **Do NOT modify** `Percolator.Domain`, `Percolator.Application`, `Percolator.Infrastructure`, or `Percolator.Desktop*`.
- **Mandatory Stop-and-Ask Rule**: If removing any shortcut exposes a missing capability in core layers, STOP and ask the user before proceeding.

#### 1. Concrete Changes
1. **ReadModels (`Percolator.Simulator/Features/Nodes/NodeModels.cs` & `PersonaNodeFacade.cs`)**:
   - Add `PublicIdentityId? RemotePeerId = null` to simulator `ConversationSummaryReadModel` and map it directly from `c.RemotePeerId` in `GetConversationsAsync` (`Percolator.Apps.Chat.Features.Messaging.ConversationSummaryReadModel` already exposes `PublicIdentityId? RemotePeerId`).
   - Add `bool IsRead = false, bool IsEdited = false` to `ChatMessageReadModel` and map them directly from `m.ReadAtUnixMs.HasValue` and `m.EditedAtUnixMs.HasValue` in `GetTranscriptAsync` (`SimulatorChatMessageReadModel` already exposes `ReadAtUnixMs` and `EditedAtUnixMs`). Do **not** add `IsDeleted` (`SimulatorChatQueryService.GetTranscriptAsync` already filters `!m.IsTombstone`).
2. **Read Receipts (`IPersonaNodeFacade.cs` & `PersonaNodeFacade.cs`)**:
   - Add `Task<DomainResult> MarkConversationReadAsync(ChannelId channelId, CancellationToken ct = default)` delegating to `IChatService.MarkAsReadAsync`.
3. **Peer Introductions (`PersonaNodeFacade.cs` & `PersonaConversationsTabViewModel.cs`)**:
   - Replace dummy `DomainResult.Success()` stubs in `IntroducePeersAsync` (`IChatService.RequestIntroductionConsentAsync`) and `RespondToIntroductionConsentAsync(IntroductionConsentId consentId, bool accept, CancellationToken ct = default)` (`IChatService.RespondToIntroductionConsentAsync`), and wire reactive introduction consent notifications into `PersonaConversationsTabViewModel`.
4. **Keep Required Profile Capability Dispatch & Delete Orphaned `SendInvitationAsync`**:
   - **Keep** `ShareProfileCapabilityCommand` in `PersonaNodeFacade.ApproveInboundRequestAsync` (verified: `InboundConnectionWorkflow` does not send a separate mailbox-capability payload on approval; `ChatPayloadHandler.HandleProfileCapabilityAsync` is the real handler that installs the approver's routing capability on the requester).
   - **Unconditionally delete** `GroupInvitationService.SendInvitationAsync` (`Percolator.Apps.Chat/Features/GroupInvitations/GroupInvitationService.cs:33`) and its 2 dead-code tests in `GroupInvitationServiceTests.cs` (lines 88 & 107)—verified zero production callers.
5. **Remove Manual Crypto Engine Instantiation (`PersonaNodeFacade.cs`)**:
   - Replace **both** `new Percolator.Infrastructure.Security.SignalCryptoEngine(...)` sites in `PersonaNodeFacade.cs` (lines **787** and **834**) with `scope.ServiceProvider.GetRequiredService<ICryptoEngine>()`.

#### 2. Acceptance Criteria
- [ ] `Percolator.Simulator` builds cleanly; zero `new SignalCryptoEngine` or dummy `DomainResult.Success()` introduction stubs remain.
- [ ] **Minimal, High-Value Tests Only**: Do **not** write mock-heavy unit tests for `PersonaNodeFacade` or ViewModels—verify via headless Scenarios `02`, `03`, `04`, `05`, `06`.

---

### Ticket `SIM-013` - Scenario Harness Real Assertions & Strict 1:1 Routing

- **Scope**: Eliminate all non-file-transfer stubbed assertions (`// Passed`), no-op steps (`MarkConversationReadStep`), and the blind `ResolveDirectChannelIdAsync` / `ChannelId.DeterministicForDirect` cheat in `ScenarioRunnerService.cs`.
- **Dependencies**: `SIM-012`.
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Simulator`, `Percolator.Simulator.Tests`. **Do NOT modify** `Percolator.Domain`, `Percolator.Application`, `Percolator.Apps.*`, `Percolator.Infrastructure`, or `Percolator.Desktop*`.

#### 1. Concrete Changes (`ScenarioRunnerService.cs`)
1. **Scenario-Scoped Hybrid Log & Telemetry Capture**:
   - At scenario start, subscribe `ScenarioContext` to `_logSink.LogStream` and `IProtocolTelemetryStateService.EventRecorded` (disposed on scenario completion) into thread-safe `ConcurrentQueue` buffers so assertions inspect only the current run's events.
2. **Replace All Non-File-Transfer Stubbed Assertions** (poll up to 10–12s via facades only; throw `ScenarioAssertionException` on failure):
   - `AssertMessageReadAssertion`: Poll `GetTranscriptAsync` on the sender until the target message has `IsRead == true`.
   - `AssertZeroErrorsAssertion` (**Hybrid**): Assert zero `IsError == true` entries in the run's captured `ProtocolTelemetryEvent`s **and** zero `LogLevel >= LogLevel.Error` entries in the run's captured `SimulatorLogEntry` list.
   - `AssertLogContainsCodeAssertion` (**Hybrid**): Assert the expected code appears in either the run's captured `SimulatorLogEntry` list **or** `ProtocolTelemetryEvent`s (`StatusText` / `RpcOrEventName`).
   - `AssertHostedOpkCountAssertion`: Throw `ScenarioAssertionException` on `match.OneTimePreKeyCount < a.ExpectedCount` instead of only logging.
   - `AssertMailboxQueueDepthAssertion`: Throw `ScenarioAssertionException` if `totalEnvelopes != a.ExpectedDepth`.
   - `AssertReactionPresentAssertion`: Fix inverted conditional (`if (!reactionFound)` currently logs "verified" and exits cleanly).
   - `AssertMessageEditedAssertion` & `AssertMessageTombstonedAssertion`: For edited, verify a message with `IsEdited == true` and the expected updated text exists in `GetTranscriptAsync`; for tombstoned, verify the original text is absent from `GetTranscriptAsync` (since `SimulatorChatQueryService.GetTranscriptAsync` filters `!m.IsTombstone`). Throw `ScenarioAssertionException` on failure.
   - `AssertProfileSyncedAssertion`: Verify actual profile display names/avatars rather than unconditionally logging success.
3. **Replace `MarkConversationReadStep` No-Op**:
   - Delegate to `IPersonaNodeFacade.MarkConversationReadAsync`.
4. **Fix Blind 1:1 Channel Resolution (`ResolveDirectChannelIdAsync`)**:
   - Filter strictly by `c.RemotePeerId == recipient.PublicIdentityId` instead of `convs.FirstOrDefault(c => !c.IsGroup)`.
   - Delete the out-of-band `ChannelId.DeterministicForDirect(...)` fallback and throw `ScenarioExecutionException` if no direct channel exists between the specified pair.

#### 2. Acceptance Criteria
- [ ] Zero `DeterministicForDirect`, zero non-file-transfer `// Passed` stubs, and zero `MarkConversationReadStep` no-ops remain in `ScenarioRunnerService.cs`.
- [ ] Scenarios `02`, `03`, `04`, `05`, and `06` pass real, non-stubbed assertions over real localhost TLS 1.3 gRPC.

---

### Ticket `SIM-014` - Swarm File Transfer Wiring (`08-swarm-file-transfer.json`) & Full-Solution Gate

- **Scope**: Wire `Percolator.Apps.FileTransfer` (`IFileTransferActionHandler` & `IFileTransferQueryService`) onto `IPersonaNodeFacade`, implement all file-transfer steps and SHA-256 integrity assertions in `ScenarioRunnerService.cs`, fix `08-swarm-file-transfer.json` sequencing, and pass `dotnet test Percolator.sln` 100%.
- **Dependencies**: `SIM-013`.
- **Allowed Projects to Modify / Compile Scope**: `Percolator.Simulator`, `Percolator.Simulator.Tests`, `Percolator.ApplicationIntegrationTests`, `Percolator.Desktop*` (only if broken), and `Percolator.Web` (only if broken). **Do NOT modify** `Percolator.Domain`, `Percolator.Application`, `Percolator.Apps.*`, or `Percolator.Infrastructure` without stopping to ask.

#### 1. Concrete Changes
1. **File Transfer Facade Adapters (`IPersonaNodeFacade.cs` & `PersonaNodeFacade.cs`)**:
   - `services.AddFileTransferApp()` is **already registered** in `SimulatedPersonaHost.cs:211` and `IFileTransferActionHandler` is already resolved in `PersonaNodeFacade.cs:542`. Delegate strictly to the persona's own `IFileTransferActionHandler` and `IFileTransferQueryService`:
     - `AcceptFileTransferAsync(TransferSessionId sessionId, RootDirectoryPath destinationFolder, CancellationToken ct = default)`
     - `PauseFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)`
     - `ResumeFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)`
     - `CancelFileTransferAsync(TransferSessionId sessionId, TransferTerminationReason reason, CancellationToken ct = default)`
     - `GetFileTransfersAsync(CancellationToken ct = default)` → `Task<IReadOnlyList<TransferSessionReadModel>>`
2. **File Transfer Steps & Assertions (`ScenarioRunnerService.cs` & `08-swarm-file-transfer.json`)**:
   - `InitiateFileTransferStep`: Compute and store the source bundle's SHA-256 hash in `ScenarioContext`.
   - `AcceptFileTransferStep`: Create a persona-scoped temp destination directory, record it in `ScenarioContext`, and invoke `AcceptFileTransferAsync`.
   - `InjectLateDownloaderStep`: Wait until the active downloader's progress hits `progressThreshold` (`0.5`), then invoke `AcceptFileTransferAsync` on the late joiner (recording its destination directory in `ScenarioContext`).
   - `PauseFileTransferStep`, `ResumeFileTransferStep`, `CancelFileTransferStep`: Delegate to `Pause`/`Resume`/`CancelFileTransferAsync`.
   - `AssertFileTransferCompletedAssertion`: Poll `GetFileTransfersAsync` until the target session reaches `Completed` and verify output files exist on disk in the recipient's destination directory recorded in `ScenarioContext`.
   - `AssertFileIntegrityVerifiedAssertion`: Compute SHA-256 of the downloaded bundle files on disk and assert exact match against the source bundle SHA-256 recorded in `ScenarioContext`.
   - Update `08-swarm-file-transfer.json` so `Charlie` handshakes with `Alice` before transfer start, `InitiateFileTransfer` lists `"recipientAliases": ["Bob", "Charlie"]` (so Charlie receives the offer), and `AcceptFileTransfer` for `Bob` runs *before* `InjectLateDownloader` for `Charlie`.
3. **Full-Solution Integration Gate**:
   - Update any affected tests in `Percolator.ApplicationIntegrationTests` and run `dotnet test Percolator.sln`.

#### 2. Acceptance Criteria
- [ ] Zero `Task.Delay(100)` no-op steps or `// Passed` assertion stubs remain in `ScenarioRunnerService.cs`.
- [ ] Scenario `08` passes real, non-stubbed completion and SHA-256 integrity assertions over real localhost TLS 1.3 gRPC.
- [ ] **Minimal, High-Value Tests Only**: Do **not** write mock-heavy unit tests for `PersonaNodeFacade` or `ScenarioRunnerService`.
- [ ] `dotnet test Percolator.sln` passes 100%.

---

### Ticket `SIM-014A` - Final End-to-End Fidelity, Zero-Peeking & Hygiene Gate

- **Scope**: Final mandatory AI self-audit across the entire solution proving **zero memory peeking**, **zero network/protocol bypasses**, zero stubs/no-ops, and 100% green tests before declaring the plan complete.
- **Dependencies**: `SIM-014`.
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
     # No stubbed assertions, silent no-op delays, or out-of-band ChannelId fabrication
     git grep -n "Task\.Delay(100)\|// Passed\|DeterministicForDirect" -- source/Percolator.Simulator/Features/Scenarios/

     # No manual crypto engine instantiation, direct relay gRPC bypasses, or Lazy<T> DI hacks
     git grep -n "new .*SignalCryptoEngine\|AnonymousGroupRelayServiceClient\|Lazy<" -- "source/Percolator.Simulator/**/*.cs"
     ```
  3. **End-to-End Real-Network Scenarios**: Run headless `--replay` for Scenarios `02`, `03`, `04`, `05`, `06`, and `08` over real localhost TLS 1.3 gRPC—confirm 100% pass with zero errors.
  4. **Full Solution Build & Test**: Run `dotnet test Percolator.sln` and verify 100% green across all test projects.
  5. **Repo Hygiene**: Run `git status` and confirm zero 0-byte, `.new`, `.bak`, or orphaned duplicate files.


