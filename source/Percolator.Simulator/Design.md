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

## 4. Greenfield Implementation Plan (SIM-001 through SIM-011)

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
    SIM010["SIM-010: Simulator Group V2 Integration & Group Scenario Fidelity"]
    SIM011["SIM-011: Simulator Protocol Fidelity Audit & Anti-Bypass Eradication"]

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
    SIM009 --> SIM010
    SIM010 --> SIM011
```

---

### Ticket `SIM-001` - Foundation Teardown, R3 Avalonia Setup, Dark Theme & Platform Abstractions

- **Scope**: Clean deletion of obsolete legacy card UI, state bus, peeking coordinators, and retired discovery subsystem. Upgrade project dependencies to compile-time bindings and R3 v1.3.1. Implement dark IDE theme tokens and platform service abstractions.
- **Dependencies**: None.

#### 1. Files to DELETE
```text
Percolator.Simulator/Features/Shell/ContextualActionBarView.axaml (.axaml.cs, ViewModel.cs)
Percolator.Simulator/Features/Shell/WorkbenchView.axaml (.axaml.cs, ViewModel.cs)
Percolator.Simulator/Features/Shell/RosterTreeView.axaml (.axaml.cs, ViewModel.cs)
Percolator.Simulator/Features/Shell/TopGlobalToolbarView.axaml (.axaml.cs, ViewModel.cs)
Percolator.Simulator/Features/Shell/DesignDataService.cs
Percolator.Simulator/Features/Shell/ISelectionStateService.cs
Percolator.Simulator/Features/Shell/ISimulatorStateBus.cs
Percolator.Simulator/Features/Shell/SimulatorEventBusExtensions.cs
Percolator.Simulator/Features/Shell/SimulatorStateSignal.cs
Percolator.Simulator/Features/Shell/IStatusToastService.cs
Percolator.Simulator/Features/Shell/UiTaskRunner.cs
Percolator.Simulator/Features/Shell/CoalescedActionGate.cs
Percolator.Simulator/Features/Shell/SimulatedNodeSummary.cs
Percolator.Simulator/Features/Topology/PersonaCardView.axaml (.axaml.cs, ViewModel.cs, PersonaCardDependencies.cs)
Percolator.Simulator/Features/Topology/PersonaConnectPeerFlyoutViewModel.cs
Percolator.Simulator/Features/Topology/PersonaInvitationExportFlyoutViewModel.cs
Percolator.Simulator/Features/Topology/RelayRegistrationFlyoutViewModel.cs
Percolator.Simulator/Features/Topology/ISimulatedWorldStateService.cs
Percolator.Simulator/Features/Topology/SimulatorAdvertisedHostKind.cs
Percolator.Simulator/Features/Topology/SimulatorNetworkHelper.cs
Percolator.Simulator/Features/Topology/SimulatorNotifyingAppRouterDecorator.cs
Percolator.Simulator/Features/RelayedChat/RelayCardView.axaml (.axaml.cs, ViewModel.cs)
Percolator.Simulator/Features/RelayedChat/RemoteRelayHost.cs
Percolator.Simulator/Features/RelayedChat/RelayChatCoordinator.cs
Percolator.Simulator/Features/RelayedChat/RelayProvisioningCoordinator.cs
Percolator.Simulator/Features/RichChatAndProfiles/RichChatActionCoordinator.cs
Percolator.Simulator/Features/RichChatAndProfiles/ProfileSyncCoordinator.cs
Percolator.Simulator/Features/GroupMessaging/GroupChatCoordinator.cs
Percolator.Simulator/Features/GroupMessaging/GroupPanelView.axaml (.axaml.cs, ViewModel.cs)
Percolator.Simulator/Features/Pairing/QuickPairCoordinator.cs
Percolator.Simulator/Features/DirectChat/AutopilotPongResponder.cs
Percolator.Simulator/Features/DirectChat/ChatMessageItemViewModel.cs
Percolator.Simulator/Features/Logging/LogDockView.axaml (.axaml.cs, ViewModel.cs)
Percolator.Simulator/Features/Scenarios/FlightRecorderView.axaml (.axaml.cs, ViewModel.cs, FlightRecorderStateService.cs, IFlightRecorderStateService.cs)
Percolator.Simulator/Features/Chaos/ISimulatorChaosController.cs (SimulatorChaosController.cs, ChaosRelayMailboxCapabilityStoreDecorator.cs, SimulatorChaosTransportDispatcherDecorator.cs)
Percolator.Simulator.Tests/Chaos/SimulatorChaosDecoratorTests.cs
Percolator.Simulator.Tests/Chaos/SimulatorChaosTransportDispatcherDecoratorTests.cs
Percolator.Simulator.Tests/Topology/PersonaConnectPeerFlyoutViewModelTests.cs
Percolator.Simulator.Tests/Topology/PersonaInvitationExportFlyoutViewModelTests.cs
Percolator.Simulator.Tests/Topology/RelayRegistrationFlyoutViewModelTests.cs
Percolator.Simulator.Tests/Pairing/*
Percolator.Simulator.Tests/RelayedChat/*
```

#### 2. Files to MODIFY
- `Percolator.Simulator/Percolator.Simulator.csproj`:
  - Add `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>`.
  - Update `R3` to `1.3.1` and add `R3Extensions.Avalonia` `1.3.1`.
- `Percolator.Simulator/Program.cs`:
  - Add `.UseR3()` to `AppBuilder.Configure<App>()`.
- `Percolator.Simulator/App.axaml`:
  - Merge `Theme/SimulatorDarkTheme.axaml` resource dictionary.
- `Percolator.Simulator/App.axaml.cs`:
  - Register `ObservableSystem.RegisterUnhandledExceptionHandler(...)`.
  - Register `TimeProvider.System` as singleton `TimeProvider`.
- `Percolator.Simulator/Features/Shell/ViewModelBase.cs`:
  - Inherit `ObservableValidator, IDisposable`.
  - Add `protected DisposableBag Bag;` and `public virtual void Dispose() => Bag.Dispose();`.

#### 3. Files to CREATE
- `Percolator.Simulator/Theme/SimulatorDarkTheme.axaml`:
  - Semantic color resources from [`ui-design.md`](ui-design.md) §3:
    - `BgCanvas`: `#121418`, `BgSurface`: `#1A1D24`, `BgSubtle`: `#222630`, `BorderSubtle`: `#2D323E`.
    - `TextPrimary`: `#E6EDF3`, `TextSecondary`: `#8B949E`, `TextMonospace`: `#7EE787`.
    - `AccentPrimary`: `#2F81F7`, `StatusActive`: `#2EA043`, `StatusPending`: `#D29922`, `StatusDanger`: `#F85149`, `BadgeRelay`: `#A371F7`.
    - Corner radius tokens: `ControlCornerRadius` (4px), `CardCornerRadius` (6px), `OverlayCornerRadius` (8px).
- `Percolator.Simulator/Platform/ISimulatorDialogService.cs` & `AvaloniaSimulatorDialogService.cs`:
  ```csharp
  namespace Percolator.Simulator.Platform;
  public interface ISimulatorDialogService
  {
      Task<bool> ShowConfirmationAsync(string title, string message, string confirmText = "Confirm", string cancelText = "Cancel");
  }
  ```
- `Percolator.Simulator/Platform/ISimulatorClipboardService.cs` & `AvaloniaSimulatorClipboardService.cs`:
  ```csharp
  namespace Percolator.Simulator.Platform;
  public interface ISimulatorClipboardService
  {
      Task SetTextAsync(string text);
      Task<string?> GetTextAsync();
  }
  ```
- `Percolator.Simulator/Platform/ISimulatorFilePickerService.cs` & `AvaloniaSimulatorFilePickerService.cs`:
  ```csharp
  namespace Percolator.Simulator.Platform;
  public interface ISimulatorFilePickerService
  {
      Task<string?> PickOpenFileAsync(string title, string[]? filters = null);
  }
  ```
- `Percolator.Simulator/Platform/Windowing/IDialogContext.cs`, `DialogContext.cs`, `IWindowManager.cs`, `WindowManager.cs`:
  - Shared modal windowing and dialog lifecycle pattern mirroring `Percolator.Desktop` in namespace `Percolator.Common.Windowing`.
  - Supports `IDialogContext`, `IDialogContext<TData>`, `IDialogResultContext<TResult>`, and `IDialogContext<TData, TResult>`.
  - Windows are decorated with `[DialogFor(typeof(TViewModel))]` and resolved automatically via source-generated `GeneratedDialogRegistry` emitted by `Percolator.Desktop.Generators`.
- `Percolator.Simulator/Converters/PngBytesToBitmapConverter.cs`:
  - `IValueConverter` converting `byte[]?` PNG data to Avalonia `Bitmap?` with zero memory leaks.

#### 4. Acceptance Criteria
- [ ] `Percolator.Simulator.csproj` builds cleanly with `AvaloniaUseCompiledBindingsByDefault=true`.
- [ ] Zero references to deleted legacy files or `ISimulatedWorldStateService` remain in the solution.
- [ ] `ViewModelBase` provides spec-compliant `DisposableBag` and validation.

---

### Ticket `SIM-002` - Node Host Decoupling, gRPC Wire Telemetry Interceptors & Scoped Node Facades

- **Scope**: Refactor `SimulatedPersonaHost` into an isolated, pure client managing `0..N` linked Exchanges (Option 3A) with zero RAM peeking. Refactor `SimulatedRelayHost` with canonical port leasing, policy hot-reload (including `SwarmTracker` and `TransferPipe`), and opaque queries. Implement client/server gRPC interceptors for wire telemetry and network chaos. Implement `IPersonaNodeFacade` and `IExchangeNodeFacade`.
- **Dependencies**: `SIM-001`.

#### 1. Files to MODIFY
- `Percolator.Simulator/Features/Topology/ISimulatedPersonaHost.cs` & `SimulatedPersonaHost.cs`:
  - Remove all dependencies on `ISimulatedWorldStateService`, `ISimulatorStateBus`, and `HomeRelay`.
  - Store and manage linked Exchanges via `IRelayDirectory` and `IRelayMailboxProvisioner`.
  - Wire `SimulatorGrpcTelemetryClientInterceptor` and `NetworkControlGrpcInterceptor` into outbound channel construction.
  - Implement native own-container actions:
    - Profile sync/reroll (`RerollProfileAsync`): reads own `IPeerContactRepository` and uploads to linked Exchanges.
    - Group operations (`CreateGroupAsync`, `SendGroupMessageAsync`, `EvictGroupMemberAsync`): admin resolves member tokens from own `IPeerMailboxRoutingRepository`.
    - E2E Chat Introductions: handles consent request/response and candidate card issuance over Double Ratchet.
    - File Transfer: initializes transfer sessions via `IFileTransferActionHandler`.
- `Percolator.Simulator/Features/RelayedChat/ISimulatedRelayHost.cs` & `SimulatedRelayHost.cs`:
  - Remove `ISimulatorStateBus`; expose node-local `ReadOnlyReactiveProperty<bool> IsOnline`.
  - Register `SimulatorGrpcTelemetryServerInterceptor` in `AddGrpc()`.
  - Lease canonical port in `5100-5199` via `IPortReservationService`.
  - Hold `RelayHostingPolicyHolder` for live hot-reloading.
- `Percolator.Simulator/Features/RelayedChat/ISimulatorRelayQueryService.cs` & `SimulatorRelayQueryService.cs`:
  - Return strictly opaque CQRS read models (`BlindedRoutingToken` hex, envelope count, bytes, `[EncryptedPackage: N bytes]`, OPK counts, group epochs). Zero plaintext exposure.

#### 2. Files to CREATE
- `Percolator.Simulator/Features/Telemetry/ProtocolTelemetryEvent.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.Telemetry;
  public enum TelemetryCategory { GrpcCall, OutboxJob, SecurityEvent, ErrorAndChaos }
  public enum TelemetryChannelPool { Authenticated, Unauthenticated, GroupRelay, Internal }
  public sealed record ProtocolTelemetryEvent(
      Guid EventId,
      DateTimeOffset TimestampUtc,
      TelemetryCategory Category,
      string SourceLabel,
      string DestinationLabel,
      TelemetryChannelPool ChannelPool,
      string RpcOrEventName,
      string TargetOrPayloadId,
      string StatusText,
      bool IsError,
      double DurationMs,
      string? RawDetailsJson = null,
      string? RawPayloadHexPreview = null);
  ```
- `Percolator.Simulator/Features/Telemetry/SimulatorGrpcTelemetryClientInterceptor.cs` & `SimulatorGrpcTelemetryServerInterceptor.cs`:
  - Intercept unary and streaming gRPC calls, logging `ProtocolTelemetryEvent` entries to `IProtocolTelemetryStateService`.
- `Percolator.Simulator/Features/Chaos/NetworkControlGrpcInterceptor.cs`:
  - Intercept client RPCs: pause dispatch when `IsTrafficPaused` is active; inject latency/jitter delays; drop packets at configured rate throwing `RpcException(StatusCode.Unavailable)`.
- `Percolator.Simulator/Features/Nodes/IPersonaNodeFacade.cs` & `PersonaNodeFacade.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.Nodes;
  public interface IPersonaNodeFacade
  {
      SimulatedNodeId NodeId { get; }
      PublicIdentityId PublicIdentityId { get; }
      string DisplayName { get; }
      byte[] IdenticonPng { get; }
      ReadOnlyReactiveProperty<bool> IsDrainActive { get; }
      Observable<PersonaDomainEvent> Events { get; }

      Task SetDrainActiveAsync(bool active);
      Task<IReadOnlyList<LinkedExchangeReadModel>> GetLinkedExchangesAsync(CancellationToken ct = default);
      Task<DomainResult> LinkExchangeAsync(RelayEndpoint endpoint, CancellationToken ct = default);
      Task<DomainResult> UnlinkExchangeAsync(RelayEndpoint endpoint, CancellationToken ct = default);
      Task<DomainResult> ForceReDrainAsync(RelayEndpoint endpoint, CancellationToken ct = default);

      Task<DomainResult<string>> CreateInvitationAsync(RelayEndpoint endpoint, CancellationToken ct = default);
      Task<DomainResult> ConnectWithInvitationAsync(string inviteUri, CancellationToken ct = default);
      Task<IReadOnlyList<PendingInboundRequestReadModel>> GetPendingInboundRequestsAsync(CancellationToken ct = default);
      Task<DomainResult> ApproveInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default);
      Task<DomainResult> RejectInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default);
      Task<DomainResult> BlockInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default);

      Task<IReadOnlyList<ConversationSummaryReadModel>> GetConversationsAsync(CancellationToken ct = default);
      Task<IReadOnlyList<ChatMessageReadModel>> GetTranscriptAsync(ChannelId channelId, CancellationToken ct = default);
      Task<DomainResult> SendDirectMessageAsync(ChannelId channelId, string text, TimeSpan? expireAfter = null, CancellationToken ct = default);
      Task<DomainResult> EditMessageAsync(ChannelId channelId, MessageId messageId, string newText, CancellationToken ct = default);
      Task<DomainResult> AddReactionAsync(ChannelId channelId, MessageId messageId, string emoji, CancellationToken ct = default);
      Task<DomainResult> DeleteMessageAsync(ChannelId channelId, MessageId messageId, CancellationToken ct = default);
      Task<DomainResult> SendAttachmentAsync(ChannelId channelId, string filePath, CancellationToken ct = default);

      Task<DomainResult<ChannelId>> CreateGroupAsync(string title, RelayEndpoint relay, IReadOnlyList<PublicIdentityId> members, CancellationToken ct = default);
      Task<DomainResult> SendGroupMessageAsync(ChannelId channelId, string text, CancellationToken ct = default);
      Task<DomainResult> EvictGroupMemberAsync(ChannelId channelId, PublicIdentityId memberToEvict, CancellationToken ct = default);
      Task<DomainResult> RenameGroupAsync(ChannelId channelId, string newTitle, CancellationToken ct = default);

      Task<DomainResult> IntroducePeersAsync(ChannelId channelId, PublicIdentityId peerA, PublicIdentityId peerB, CancellationToken ct = default);
      Task<DomainResult> RespondToIntroductionConsentAsync(IntroductionConsentId consentId, bool accept, CancellationToken ct = default);

      Task<DomainResult> RerollProfileAsync(string? newDisplayName = null, CancellationToken ct = default);
      Task<PersonaCryptoStateReadModel> GetCryptoStateAsync(CancellationToken ct = default);
      Task<DomainResult> RotateSignedPreKeyAsync(CancellationToken ct = default);
      Task<DomainResult> ReplenishOneTimePreKeysAsync(CancellationToken ct = default);
  }
  ```
- `Percolator.Simulator/Features/Nodes/IExchangeNodeFacade.cs` & `ExchangeNodeFacade.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.Nodes;
  public interface IExchangeNodeFacade
  {
      SimulatedNodeId NodeId { get; }
      PublicIdentityId RelayIdentityId { get; }
      string DisplayName { get; }
      int BoundPort { get; }
      RelayEndpoint Endpoint { get; }
      ReadOnlyReactiveProperty<bool> IsOnline { get; }
      ReadOnlyReactiveProperty<RelayHostingPolicy> CurrentPolicy { get; }
      Observable<ExchangeDomainEvent> Events { get; }

      Task SetOnlineAsync(bool online);
      Task ApplyPolicyAsync(RelayHostingPolicy policy);
      Task<IReadOnlyList<PendingRegistrationReadModel>> GetPendingRegistrationsAsync(CancellationToken ct = default);
      Task ApproveRegistrationAsync(BlindedRoutingToken token, CancellationToken ct = default);
      Task RejectRegistrationAsync(BlindedRoutingToken token, CancellationToken ct = default);
      Task BlockRegistrationAsync(BlindedRoutingToken token, CancellationToken ct = default);

      Task<IReadOnlyList<ExchangeMailboxQueueReadModel>> GetMailboxQueuesAsync(CancellationToken ct = default);
      Task PurgeExpiredEnvelopesAsync(CancellationToken ct = default);
      Task<bool> FlipMailboxEnvelopeBitAsync(BlindedRoutingToken? token = null, int byteOffset = 0);
      Task<bool> DuplicateMailboxEnvelopeAsync(BlindedRoutingToken? token = null);
      Task<bool> ShuffleMailboxQueueAsync(BlindedRoutingToken? token = null);

      Task<IReadOnlyList<HostedPreKeySummaryReadModel>> GetHostedPreKeySummariesAsync(CancellationToken ct = default);
      Task<IReadOnlyList<HostedGroupLedgerReadModel>> GetHostedGroupLedgersAsync(CancellationToken ct = default);
  }
  ```

#### 3. Acceptance Criteria
- [ ] `SimulatedPersonaHost` contains zero references to `ISimulatedWorldStateService` or cross-node service scopes.
- [ ] `SimulatedRelayHost` leases canonical ports via `IPortReservationService` and supports live `RelayHostingPolicy` mutations without Kestrel restart.
- [ ] `NetworkControlGrpcInterceptor` correctly pauses traffic, injects latency, and drops packets per configured profile.

---

### Ticket `SIM-003` - Free-Threaded UI State Services & Core Application DI

- **Scope**: Implement the four cohesive, free-threaded UI State Services strictly obeying [`UiStateService.spec.md`](../Percolator.Desktop/spec/UiStateService.spec.md) (`[UISS-001]`-`[UISS-010]`). Register all simulator host, node, state, and platform services in `App.axaml.cs`.
- **Dependencies**: `SIM-001`, `SIM-002`.

#### 1. Files to CREATE
- `Percolator.Simulator/Features/State/Models/SelectedNodeRef.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.State.Models;
  public enum SimulatedNodeKind { Exchange, Persona }
  public readonly record struct SelectedNodeRef(SimulatedNodeId NodeId, SimulatedNodeKind Kind);
  ```
- `Percolator.Simulator/Features/State/Models/ExchangeSummary.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.State.Models;
  public sealed record ExchangeSummary(
      SimulatedNodeId NodeId,
      PublicIdentityId RelayIdentityId,
      string DisplayName,
      string EndpointText,
      int Port,
      bool IsOnline,
      RelayRegistrationStrategy Strategy,
      int HeldEnvelopeCount,
      int MailboxCount,
      int PendingModerationCount);
  ```
- `Percolator.Simulator/Features/State/Models/PersonaSummary.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.State.Models;
  public sealed record PersonaSummary(
      SimulatedNodeId NodeId,
      PublicIdentityId PublicIdentityId,
      string DisplayName,
      byte[] IdenticonPng,
      string ShortIdentityHex,
      bool IsDrainActive,
      int LinkedExchangeCount,
      int PendingRequestCount,
      int UnreadMessageCount);
  ```
- `Percolator.Simulator/Features/State/Models/NetworkChaosProfile.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.State.Models;
  public sealed record NetworkChaosProfile(int LatencyMs = 0, int PacketDropPercent = 0, int JitterMs = 0)
  {
      public bool IsActive => LatencyMs > 0 || PacketDropPercent > 0 || JitterMs > 0;
  }
  ```
- `Percolator.Simulator/Features/State/ISimulatorTopologyStateService.cs` & `SimulatorTopologyStateService.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.State;
  public interface ISimulatorTopologyStateService : IDisposable
  {
      IReadOnlyObservableList<ExchangeSummary> Exchanges { get; }
      IReadOnlyObservableList<PersonaSummary> Personas { get; }
      ReadOnlyReactiveProperty<SelectedNodeRef?> SelectedNode { get; }
      ReadOnlyReactiveProperty<bool> IsBusy { get; }

      Task<SimulatedNodeId> SpawnExchangeAsync(string displayName, int? preferredPort = null, RelayHostingPolicy? initialPolicy = null, CancellationToken ct = default);
      Task<SimulatedNodeId> SpawnPersonaAsync(string displayName, RelayEndpoint? initialRelay = null, CancellationToken ct = default);
      Task RemoveNodeAsync(SimulatedNodeId id, CancellationToken ct = default);
      void SelectNode(SelectedNodeRef? nodeRef);
      Task ResetEnvironmentAsync(CancellationToken ct = default);

      bool TryGetPersonaFacade(SimulatedNodeId id, [NotNullWhen(true)] out IPersonaNodeFacade? facade);
      bool TryGetExchangeFacade(SimulatedNodeId id, [NotNullWhen(true)] out IExchangeNodeFacade? facade);
  }
  ```
- `Percolator.Simulator/Features/State/ISimulatorNetworkControlStateService.cs` & `SimulatorNetworkControlStateService.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.State;
  public interface ISimulatorNetworkControlStateService
  {
      ReadOnlyReactiveProperty<bool> IsTrafficPaused { get; }
      ReadOnlyReactiveProperty<NetworkChaosProfile> ChaosProfile { get; }
      ReadOnlyReactiveProperty<DateTimeOffset> VirtualUtcNow { get; }

      Task WaitIfPausedAsync(CancellationToken ct = default);
      void ToggleTrafficPause();
      void SetChaosProfile(NetworkChaosProfile profile);
      void ResetFaults();
      Task AdvanceVirtualTimeAsync(TimeSpan delta, CancellationToken ct = default);
  }
  ```
- `Percolator.Simulator/Features/State/IProtocolTelemetryStateService.cs` & `ProtocolTelemetryStateService.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.State;
  public interface IProtocolTelemetryStateService
  {
      IReadOnlyObservableList<ProtocolTelemetryEvent> Events { get; }
      Observable<ProtocolTelemetryEvent> EventRecorded { get; }
      void Record(ProtocolTelemetryEvent telemetryEvent);
      void Clear();
  }
  ```
- `Percolator.Simulator/Features/State/INotificationToastStateService.cs` & `NotificationToastStateService.cs`:
  ```csharp
  namespace Percolator.Simulator.Features.State;
  public enum ToastSeverity { Information, Success, Warning, Error }
  public sealed record ToastNotification(string Title, string Message, ToastSeverity Severity);
  public interface INotificationToastStateService
  {
      ReadOnlyReactiveProperty<ToastNotification?> ActiveToast { get; }
      void Show(string title, string message, ToastSeverity severity = ToastSeverity.Information);
      void Dismiss();
  }
  ```

#### 2. Unit Tests
- **Testing Policy**: Zero unit tests required for UI State Services or ViewModels. Verification is achieved via clean compilation and scenario execution in SIM-006. Do NOT write brittle mock tests.

#### 3. Acceptance Criteria
- [ ] All state services compile cleanly with zero Avalonia threading dependencies (`[UISS-002]`).
- [ ] No `lock` blocks invoke `Subject.OnNext` or hold locks during subscriber notification (`[UISS-004]`).
- [ ] State services expose strictly read-only reactive properties and lists (`[UISS-005]`).

---

### Ticket `SIM-004` - 4-Pane Workbench Shell, Top Global Action Bar, Left Topology Rail & Creation Dialogs

- **Scope**: Build the primary layout grid (`MainWindow`), Top Action Bar (`TopBarView`), Left Topology Rail (`TopologyRailView`), and node creation modals (`AddExchangeDialog`, `AddPersonaDialog`) per [`ui-design.md`](ui-design.md) §2, §4, §5.1.
- **Dependencies**: `SIM-002`, `SIM-003`.

#### 1. Files to MODIFY
- `Percolator.Simulator/Features/Shell/MainWindow.axaml` (.axaml.cs, `MainWindowViewModel.cs`):
  - Row 0 (`Auto`): Platform compatibility warning banner.
  - Row 1 (`44px`): `<topbar:TopBarView />`.
  - Row 2 (`*`): `Grid` with Column 0 (`300px`, min 220, max 480) `<rail:TopologyRailView />`, Column 1 (`4px`) `<GridSplitter />`, Column 2 (`*`) `<ContentControl Content="{Binding ActiveInspector}" />`.
  - Row 3 (`Auto`): Collapsible `<GridSplitter />`.
  - Row 4 (`220px` collapsible): `<dock:TelemetryDockView IsVisible="{Binding IsTelemetryDockVisible.Value}" />`.
  - Toast overlay banner in outer grid.
  - Keyboard accelerators (`Ctrl+Shift+E`, `Ctrl+Shift+P`, `Ctrl+Shift+T`, `Ctrl+Space`, `Escape`).

#### 2. Files to CREATE
- `Percolator.Simulator/Features/TopBar/TopBarView.axaml` (.axaml.cs, `TopBarViewModel.cs`):
  - Left: Status indicator (`Running / Paused / Chaos`) + Virtual Clock readout (`UTC HH:mm:ss`).
  - Center: `[Pause / Resume Traffic]` button + `[Network Chaos & Clock]` button with active badge opening Flyout (sliders for Latency `0..2000 ms`, Drop `0..25%`, Jitter `0..500 ms`, buttons `[+60s]`, `[+1h]`, `[+24h]`).
  - Right: `[Automated Scenarios v]` dropdown, `[Wire Telemetry Dock]` toggle, `[Reset Environment]` danger button.
- `Percolator.Simulator/Features/TopologyRail/TopologyRailView.axaml` (.axaml.cs, `TopologyRailViewModel.cs`):
  - Section `EXCHANGES (RELAYS)` with `[+]` button; virtualized `ListBox` of `ExchangeRailItemViewModel` (status dot, name, `[ON/OFF]` switch, port, strategy badge, envelope count, mailbox count).
  - Section `PERSONAS` with `[+]` button; virtualized `ListBox` of `PersonaRailItemViewModel` (identicon, name, `[ON/OFF]` drain switch, truncated identity hex, unread badge, linked exchange count, pending request count).
- `Percolator.Simulator/Features/Dialogs/AddExchangeDialog.axaml` (.axaml.cs, `AddExchangeDialogViewModel.cs`):
  - Decorated with `[DialogFor(typeof(AddExchangeDialogViewModel))]` in namespace `Percolator.Common.Windowing`.
  - `AddExchangeDialogViewModel` injects `IDialogContext<Unit, SimulatedNodeId>` (or result context) for affirmative creation and cancellation.
  - Exchange Name input, Port mode (Auto-Lease `IPortReservationService` vs custom `5100..5199`), `RegistrationStrategy` radio buttons, `AutoApproveLocalhost` toggle, 6 `RelayFeatureFlags` checkboxes (`PreKeys`, `Profiles`, `Blobs`, `Groups`, `SwarmTracker`, `TransferPipe`).
- `Percolator.Simulator/Features/Dialogs/AddPersonaDialog.axaml` (.axaml.cs, `AddPersonaDialogViewModel.cs`):
  - Decorated with `[DialogFor(typeof(AddPersonaDialogViewModel))]` in namespace `Percolator.Common.Windowing`.
  - `AddPersonaDialogViewModel` injects `IDialogContext<Unit, SimulatedNodeId>` (or result context) for affirmative creation and cancellation.
  - Name input with randomize word-pair button, optional initial Exchange dropdown (`None` or active running Exchange).

#### 3. Acceptance Criteria
- [ ] Resizing splitters preserves pane min/max constraints without clipping.
- [ ] Inline `[ON/OFF]` switches toggle Kestrel listener or Drain loop without deselecting the active item.
- [ ] Keyboard accelerators trigger corresponding actions via declarative bindings (`[VIEW-009]`).

---

### Ticket `SIM-005` - Persona & Exchange Contextual Inspectors with All Interactive Tabs & Modals

- **Scope**: Build the Center Workspace contextual inspectors for Persona and Exchange nodes, including all interactive tabs and supporting modal dialogs per [`ui-design.md`](ui-design.md) §5.2.
- **Dependencies**: `SIM-003`, `SIM-004`.

#### 1. Files to CREATE (Persona Contextual Inspector)
- `Percolator.Simulator/Features/PersonaInspector/PersonaInspectorView.axaml` (.axaml.cs, `PersonaInspectorViewModel.cs`):
  - Header: Identicon ($48 \times 48$), Name, Identity Key hex + `[Copy]`, linked Exchange badges, `[+ Connect to Peer]`, `[Share Invitation]`, `[+ New Group]`, `[Reroll Profile]`.
  - Zero-Exchange warning banner when `LinkedExchangeCount == 0`.
  - Tab 1 (`PersonaConversationsTabView`): Roster sub-column (Direct + Group channels + E2E Introduction consent banner + `🤝 Introduce Contact ▼` flyout); timeline sub-column with virtualized bubbles, crypto badges (`[Double Ratchet: Step N, DH #M]` / `[SenderKey: Epoch E]`), hover toolbar (`Reply`, `Edit`, `React`, `Delete Tombstone`), composer dock (TTL dropdown, attachment button, multi-line text input).
  - Tab 2 (`PersonaInboundRequestsTabView`): Pending TOFU handshakes table with `[Approve (TOFU)]`, `[Reject]`, `[Block]`; pending group invitations table with `[Accept & Join]`, `[Decline]` (invitations arrive over pairwise relayed channels and are actionable only by the invitee, never the inviter).
  - Tab 3 (`PersonaCryptoTabView`): Identity key hex, SPK card with `[Rotate SPK Now]`, OPK pool gauge with `[Replenish Pool]`, sessions table, right-side `<SplitView>` session detail drawer.
  - Tab 4 (`PersonaExchangesTabView`): Connected Exchanges table (endpoints, tokens, stream status) with `[+ Link to Another Exchange]`, `[Force Re-Drain]`, `[Unlink]`.
- Persona Dialogs (all decorated with `[DialogFor]` and consuming `IDialogContext<TData, TResult>`):
  - `Features/Dialogs/ShareInvitationDialog.axaml` (.axaml.cs, `ShareInvitationDialogViewModel.cs`): linked Exchange selector, `percolator://invite/<base64url>` output with copy button.
  - `Features/Dialogs/ConnectToPeerDialog.axaml` (.axaml.cs, `ConnectToPeerDialogViewModel.cs`): invite URI input, reactive preview card, `[Connect]`.
  - `Features/Dialogs/NewGroupDialog.axaml` (.axaml.cs, `NewGroupDialogViewModel.cs`): group title, Exchange selector, contact checklist from own contact repository.
  - `Features/Dialogs/LinkExchangeDialog.axaml` (.axaml.cs, `LinkExchangeDialogViewModel.cs`): endpoint input / active relay picker.

#### 2. Files to CREATE (Exchange Contextual Inspector)
- `Percolator.Simulator/Features/ExchangeInspector/ExchangeInspectorView.axaml` (.axaml.cs, `ExchangeInspectorViewModel.cs`):
  - Header: Name, leased port badge (`IPortReservationService`), Kestrel `[ON/OFF]` switch, held envelopes counter, mailboxes counter.
  - Tab 1 (`ExchangePolicyTabView`): `RegistrationStrategy` radios, `AutoApproveLocalhost` toggle, 6 feature flags, numeric quotas (`MaxMailboxBytes`, `MaxMailboxes`, `EnvelopeTtl`, `MaxActiveSwarms`, `MaxConcurrentPipes`), `[Apply Policy Changes]`.
  - Tab 2 (`ExchangeModerationTabView`): Pending registration requests table with `[Approve]`, `[Reject]`, `[Block]`.
  - Tab 3 (`ExchangeMailboxesTabView`): Hosted mailboxes table; displays strictly opaque `[EncryptedPackage: N bytes]`; buttons `[Purge Expired]`, `[Flip Bit (Tamper)]`, `[Duplicate Envelope]`, `[Shuffle Queue]`.
  - Tab 4 (`ExchangePreKeysAndGroupsTabView`): Hosted prekeys table (OPK gauges) and Group ledgers table (Epoch, roster size, commit count).

#### 3. Acceptance Criteria
- [ ] Persona operations execute strictly through `IPersonaNodeFacade` (zero cross-node RAM peeking).
- [ ] Exchange operations execute strictly through `IExchangeNodeFacade` with zero plaintext leakage.
- [ ] Message composer supports disappearing message TTL, reactions, replies, tombstones, and encrypted file attachments.

---

### Ticket `SIM-006` - Protocol Telemetry Bottom Dock, Presets, Headless Runner Migration (02-06, 08) & Final Verification Gate

- **Scope**: Implement collapsible wire telemetry inspector dock with virtualized event stream, live filtering, and Protobuf/hex drawer. Implement 4 UI Scenario Presets. Migrate `ScenarioRunnerService`, `ScenarioCliRunner`, and headless JSON scenarios `02`, `03`, `04`, `05`, `06`, and `08` onto facades. Enforce automated spec and anti-shortcut verification gates.
- **Dependencies**: `SIM-003`, `SIM-004`, `SIM-005`.

#### 1. Files to CREATE
- `Percolator.Simulator/Features/TelemetryDock/TelemetryDockView.axaml` (.axaml.cs, `TelemetryDockViewModel.cs`):
  - Search input (debounced 150ms via R3), Node filter dropdown, category toggles (`gRPC`, `Outbox`, `Security`, `Chaos`), `[Auto-Scroll]`, `[Clear]`.
  - Virtualized `DataGrid` (Time, Source, Dest/Relay, RPC/Event + pool badge, Target ID, Status).
  - Collapsible `<SplitView>` details drawer displaying Protobuf dump, headers, and hex preview.
- `Percolator.Simulator/Features/Scenarios/Presets/ISimulatorPresetRunner.cs` & `SimulatorPresetRunner.cs`:
  1. `1:1 Double Ratchet Symmetric Exchange`
  2. `Multi-Exchange Shared Mailboxes (Option 3A)`
  3. `Offline Mailbox Buffering & Recovery`
  4. `Group V2 Epoch Rotation & Member Eviction`

#### 2. Files to MODIFY
- `Percolator.Simulator/Scenarios/04-rich-chat-and-virtual-clock.json` (replace `InitiateDirectHandshake` with `InitiateRelayedHandshake`).
- `Percolator.Simulator/Scenarios/05-advanced-chat-and-profiles.json` (replace `InitiateDirectHandshake` with `InitiateRelayedHandshake`).
- `Percolator.Simulator/Scenarios/06-group-chat-and-epochs.json` (replace `InitiateDirectHandshake` with `InitiateRelayedHandshake`).
- `Percolator.Simulator/Scenarios/08-swarm-file-transfer.json` (migrate steps to persona file transfer actions).
- `Percolator.Simulator/Features/Scenarios/ScenarioRunnerService.cs` & `ScenarioCliRunner.cs`:
  - Rewire entirely onto `ISimulatorTopologyStateService`, `IPersonaNodeFacade`, and `IExchangeNodeFacade`.
  - Delete all legacy coordinator and direct P2P step branches.

#### 3. Automated Verification Gate
- Run automated codebase audit commands:
  ```powershell
  # 1. Zero WorldState / cross-node container peeking
  git grep "WorldState\|_worldState" -- source/Percolator.Simulator
  # Expected: 0 matches

  # 2. Zero IServiceProvider in ViewModels
  git grep "IServiceProvider" -- source/Percolator.Simulator/Features/**/*ViewModel.cs
  # Expected: 0 matches

  # 3. Zero Avalonia UI types in ViewModels
  git grep -E "using Avalonia(\.Controls|\.Layout|\.Media|\.Input);" -- source/Percolator.Simulator/Features/**/*ViewModel.cs
  # Expected: 0 matches

  # 4. Zero Dispatcher.UIThread in UI State Services
  git grep -E "(Dispatcher\.UIThread|Avalonia\.Threading)" -- source/Percolator.Simulator/Features/State/
  # Expected: 0 matches
  ```
- Build and execute full test suite:
  ```powershell
  dotnet test source/Percolator.Simulator.Tests/Percolator.Simulator.Tests.csproj
  dotnet test Percolator.sln
  ```

#### 4. Acceptance Criteria
- [ ] All 4 UI Scenario Presets and all 6 Headless JSON Scenarios (`02`, `03`, `04`, `05`, `06`, `08`) execute cleanly over localhost TLS 1.3 gRPC.
- [ ] Telemetry dock virtualizes and filters live RPC streams with sub-millisecond overhead.
- [ ] Static anti-shortcut scan and full solution tests pass 100%.

---

### Ticket `SIM-007` - Group V2 Signal Protocol Alignment: `Percolator.Domain` & Unit Tests

- **Scope**: Update `Percolator.Domain` aggregates, value objects, domain events, and `Percolator.Domain.Tests` to align with Signal's Private Group System (Groups V2) (`source/session-flow.md` §6–§9).
- **Dependencies**: `SIM-006`.
- **Build Note**: Working inside-out from `Percolator.Domain`; downstream projects (`Application`, `Apps.Chat`, `Infrastructure`, `Simulator`) are expected to fail compilation until `SIM-008`–`SIM-010` complete.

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
   - **Genesis**: `GroupChannel.Create(...)` adds the creator with `State = new MembershipState.Active(EpochNumber.Initial, utcNow)`, `Role = ChannelRole.Admin`. Any initial invitees are added via `InviteMember(...)` with `State = new MembershipState.Invited(creatorId, utcNow)`.
   - **Mutations** (every structural mutation increments `CurrentEpoch` 1:1 with the Relay `Revision` per `session-flow.md` §6.2):
     - `InviteMember(PublicIdentityId actorId, PublicIdentityId inviteeId, ChannelRole role, IDateTimeProvider timeProvider)` → requires `actorId` is `Active` `Admin`, adds member with `MembershipState.Invited(actorId, utcNow)`, increments `CurrentEpoch`, emits `MemberInvitedEvent(ChannelId, inviteeId, actorId, role, CurrentEpoch, utcNow)`.
     - `PromotePendingMember(PublicIdentityId memberId, IDateTimeProvider timeProvider)` → **self-promotion** (actor is `memberId` itself; no admin required). Requires `memberId` is `Invited`, transitions to `MembershipState.Active(CurrentEpoch.Next(), utcNow)`, increments `CurrentEpoch`, emits `MemberJoinedEvent(ChannelId, memberId, member.Role, CurrentEpoch, utcNow)`.
     - `DeclineInvitation(PublicIdentityId memberId, IDateTimeProvider timeProvider)` → **self-decline**. Requires `memberId` is `Invited`, transitions to `MembershipState.Declined(utcNow)`, increments `CurrentEpoch`, emits `MemberInvitationDeclinedEvent(ChannelId, memberId, CurrentEpoch, utcNow)`.
     - `ExpireInvitation(PublicIdentityId memberId, IDateTimeProvider timeProvider)` → requires `memberId` is `Invited`, transitions to `MembershipState.Expired(utcNow)` (local sweep).
     - `RemoveMember(PublicIdentityId actorId, PublicIdentityId targetId, IDateTimeProvider timeProvider)` → requires `actorId` is `Active` `Admin`, removes `targetId`, increments `CurrentEpoch`, emits `MemberRemovedEvent`.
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
- [ ] `Percolator.Domain` and `Percolator.Domain.Tests` build and pass 100%.
- [ ] `GroupChannel` enforces `Invited` → `Active` / `Declined` / `Expired` transitions and exposes `ActiveMembers` strictly excluding non-active members.
- [ ] `RelayGroupLedger` no longer persists `ActiveRoutingTokens` and supports `PendingMember` self-promotion/decline mutations.

---

### Ticket `SIM-008` - Group V2 Signal Protocol Alignment: `Percolator.Application`, `Percolator.Apps.Chat` & Unit Tests

- **Scope**: Implement Signal-aligned Group V2 application services, lazy Sender Key distribution, on-demand pairwise session establishment, `GroupLifecycleService` extraction, and ingress handler cleanup across `Percolator.Application`, `Percolator.Apps.Chat`, and their unit test projects.
- **Dependencies**: `SIM-007`.
- **Build Note**: `Percolator.Infrastructure` and `Percolator.Simulator` are expected to fail compilation until `SIM-009`–`SIM-010` implement the updated ports.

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
    2. Create `GroupChannel` (creator `Active` `Admin`; invitees added via `InviteMember` → `Invited`).
    3. Call `IAnonymousGroupRelayClient.CreateGroupAsync` (`Revision = 0`, encrypted `members` + `pendingMembers`).
    4. Persist `GroupChannel`, drain `DomainEvents`, and send `GroupInvitationMessage` (`GroupMasterKey`, `GroupPublicParams`, `Revision`, Relay info) over 1:1 to each invitee. **Zero SKDMs sent.**
  - `AcceptGroupInvitationAsync(AcceptGroupInvitationCommand command, CancellationToken ct)` (**Invitee Self-Promotion**, `session-flow.md` §7.2):
    1. Load `PendingGroupInvitation` (contains `GroupMasterKey`, `GroupPublicParams`, Relay info) and mark accepted.
    2. Call `IAnonymousGroupRelayClient.FetchGroupStateAsync` with invitee's `ZkPresentationBytes`.
    3. Call `IAnonymousGroupRelayClient.ApplyGroupChangeAsync` with `PromotePendingMemberAction` (works even if inviter is offline).
    4. Persist local `GroupChannel` (reconciled from decrypted state with self `Active`), drain `DomainEvents`, and fan out server-signed `GroupChange` to `ActiveMembers`. **Zero proactive SKDM flood.**
  - `DeclineGroupInvitationAsync(DeclineGroupInvitationCommand command, CancellationToken ct)` (`session-flow.md` §7.3):
    1. Mark `PendingGroupInvitation` declined; call `IAnonymousGroupRelayClient.ApplyGroupChangeAsync` with `DeletePendingMemberAction`.
    2. Purge any `UnknownGroupMessageRecord`s for `ChannelId`.
  - `EvictGroupMemberAsync(EvictGroupMemberCommand command, CancellationToken ct)` (`session-flow.md` §7.4):
    1. Load `GroupChannel`, call `group.RemoveMember(...)`, call `IAnonymousGroupRelayClient.ApplyGroupChangeAsync` with `DeleteMemberAction`.
    2. Persist `GroupChannel`, drain `DomainEvents` → call `IGroupKeyDistributionService.InvalidateSenderKeyAsync(...)` and fan out `GroupChange` to remaining `ActiveMembers`.
  - `ApplyInboundGroupChangeAsync(ApplyInboundGroupChangeCommand command, CancellationToken ct)`:
    - Verify relay signature, reconcile local `GroupChannel` (or fetch state if revision gap), and if a member was removed, call `InvalidateSenderKeyAsync`.
  - `ExpireStaleInvitationsAsync(CancellationToken ct)`:
    - Pure application-layer sweep (no `BackgroundService` / hosting dependency in `Apps.Chat`) transitioning `Invited` members past the 7-day TTL to `Expired`; invoked by a thin worker in `Percolator.Infrastructure` (`SIM-009`, matching `UnknownGroupMessageCachePruner`).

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
- [ ] `Percolator.Application`, `Percolator.Apps.Chat`, and their unit test projects build and pass 100%.
- [ ] Zero Sender Keys are distributed before acceptance; inbound SKDMs for non-active groups are rejected.
- [ ] Invitee acceptance self-promotes via `IAnonymousGroupRelayClient` without requiring the inviter to be online.
- [ ] Zero inline `DirectChannel.Create` forgery or cascade orchestration remains in `ChatPayloadHandler`.

---

### Ticket `SIM-009` - Group V2 Signal Protocol Alignment: `Percolator.Infrastructure` & Unit Tests

- **Scope**: Update SQLite persistence entities/repositories, `PercolatorDbContext` model configuration, gRPC contracts (`anonymous_group.proto`), `AnonymousGroupRelayEndpoint`, `GrpcAnonymousGroupRelayClient`, and the invitation-expiry background worker in `Percolator.Infrastructure`.
- **Dependencies**: `SIM-008`.
- **Database Note**: **No EF Core migration required**—the SQLite DB file will be deleted by the user before execution.

#### 1. Concrete Infrastructure Contracts (EF Core & SQLite Conventions)
> **Conventions**: Entities use `Guid` for `ChannelId`/`PublicIdentityId`, `uint` for `DeviceId`/`Epoch`/`ChainId`, `DateTimeOffset` for timestamps; repositories use `Sqlite*Repository`; `PercolatorDbContext.OnModelCreating` configures snake_case table names (`chat_*`, `vault_*`, `relay_*`) and index names (`ix_*`).

1. **SQLite Persistence**:
   - **`ChatChannelMemberEntity`** (`Persistence/Entities/ChannelEntities.cs`, table `chat_channel_members`) & **`SqliteChannelRepository`**:
     - Add `int MembershipStatus` (`0 = Active`, `1 = Invited`, `2 = Declined`, `3 = Expired`), `Guid? InvitedByIdentityId`, `uint? JoinedAtEpoch`, and `DateTimeOffset? StateChangedAtUtc`.
     - Map cleanly to/from the `MembershipState` discriminated union in `SqliteChannelRepository`.
   - **`VaultSenderKeyDistributionEntity`** (new, table `vault_sender_key_distributions`) & **`SqliteSenderKeyDistributionRepository`** (new, implements `ISenderKeyDistributionRepository`):
     - Columns: `Guid ChannelId`, `Guid RecipientIdentityId`, `uint RecipientDeviceId`, `uint ChainId`, `DateTimeOffset DistributedAtUtc`.
     - Composite PK in `PercolatorDbContext`: `entity.HasKey(e => new { e.ChannelId, e.RecipientIdentityId, e.RecipientDeviceId });` + index `ix_vault_sender_key_dist_channel_chain` on `(ChannelId, ChainId)`.
   - **Relay Group Ledger Persistence (`SqliteRelayLedgerRepository.cs` / `RelayGroupLedgerEntity`)**:
     - Remove `ActiveRoutingTokens` persistence; store `ConversationId` (`Guid`), `Epoch` (`uint`), `GroupPublicParams` (`byte[]`), and `EncryptedStateBlob` (`byte[]`).
2. **Relay gRPC Contract & Endpoint (`anonymous_group.proto`, `AnonymousGroupRelayEndpoint.cs`)**:
   - Remove `initial_routing_tokens` / `new_routing_tokens` from `CreateGroupRequest` and `CommitRosterMutationRequest`.
   - Keep RPC `CommitRosterMutation` (or alias `ApplyGroupChange`) supporting `AddPendingMember`, `PromotePendingMember`, `DeletePendingMember`, `DeleteMember`, and `ModifyTitle`, returning `CommitRosterMutationResponse` with `uint32 new_revision`, `bytes change_actions`, and `bytes server_signature`.
   - Update `DispatchGroupMessageRequest` to accept sender-provided `repeated bytes target_routing_tokens` (enqueued into each target mailbox and immediately discarded from memory).
3. **`IAnonymousGroupRelayClient` & Background Worker**:
   - Implement `GrpcAnonymousGroupRelayClient : IAnonymousGroupRelayClient` in `Percolator.Infrastructure/Transport/` and register in DI.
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

---

### Ticket `SIM-010` - Simulator Group V2 Integration & Group Scenario Fidelity

- **Scope**: Wire `Percolator.Simulator` to the shared `IGroupLifecycleService` driving port (`SIM-008`) and `GrpcAnonymousGroupRelayClient` (`SIM-009`), delete all cut-off group orchestration dead code from `PersonaNodeFacade`, update group UI/presets, and implement real network-verified group scenario steps and assertions.
- **Dependencies**: `SIM-009`.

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
   - Implement `AssertMemberCannotDecryptAssertion`: verify via the target persona's own local message query service (after real wire delivery) that zero plaintext messages from the forbidden window exist in their timeline—covering (a) declining invitees vs. group ciphertext, (b) new joiners vs. pre-join ciphertext (Signal join secrecy), and (c) evicted members vs. post-eviction ciphertext (forward secrecy).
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

### Ticket `SIM-011` - Simulator Protocol Fidelity Audit: Remaining Harness Cleanup, Anti-Bypass Eradication & Integration Tests

- **Scope**: Delete or replace all remaining non-group memory-peeking, network-bypass, stubbed-assertion, no-op-step, and facade shortcut code in `Percolator.Simulator`, and verify `Percolator.ApplicationIntegrationTests` and the full solution build/test green.
- **Dependencies**: `SIM-010`.
- **Mandatory Stop-and-Ask Rule**: Deleting peeking/bypassing code may break existing simulator scenarios or UI flows—this is **expected** when a shortcut was masking a missing or broken capability in `Percolator.Domain`, `Percolator.Application`, `Percolator.Apps.Chat`, or `Percolator.Infrastructure`. **If removing a shortcut exposes a missing piece in the core layers, STOP executing the plan and ask the user how to proceed.** Never re-introduce a simulator workaround or memory-peeking cheat to make a test pass.

#### 1. Remaining Remediations

##### A. Remaining Harness Assertion Stubs & "Silent-Pass" Invalidation (`ScenarioRunnerService.cs`)
- Poll for up to a bounded timeout (10–12s), query each target persona's own local CQRS query services or the relay's own `IExchangeNodeFacade` (zero cross-persona memory peeking), and strictly throw `ScenarioAssertionException` on failure for:
  1. `AssertFileTransferCompletedAssertion`: Verify bytes written to disk and transfer session reached completion.
  2. `AssertFileIntegrityVerifiedAssertion`: Verify SHA-256 hash matches source bundle.
  3. `AssertMessageReadAssertion`, `AssertLogContainsCodeAssertion`, `AssertZeroErrorsAssertion`: Replace empty `// Passed; break;` stubs with real checks.
  4. `AssertHostedOpkCountAssertion`: Throw `ScenarioAssertionException` on `match.OneTimePreKeyCount < a.ExpectedCount` instead of only logging.
  5. `AssertMailboxQueueDepthAssertion`: Assert and throw if `totalEnvelopes != a.ExpectedDepth`.
  6. `AssertReactionPresentAssertion`: Fix inverted conditional (`if (!reactionFound)` currently logs "verified" and exits cleanly).
  7. `AssertMessageEditedAssertion` & `AssertMessageTombstonedAssertion`: Throw `ScenarioAssertionException` when edit/tombstone is not found.
  8. `AssertProfileSyncedAssertion`: Verify actual profile display names/avatars rather than unconditionally logging success.

##### B. Remaining Scenario Step No-Ops (`ScenarioRunnerService.cs`)
- Replace `Task.Delay(100)` no-ops with real protocol execution via `IPersonaNodeFacade` / `IExchangeNodeFacade` (or explicit unsupported exception):
  - `AcceptFileTransferStep` (invoke `IFileTransferActionHandler.AcceptTransferAsync`).
  - `InjectLateDownloaderStep` (mid-stream swarm join & bitfield reconciliation).
  - `PauseFileTransferStep`, `ResumeFileTransferStep`, `CancelFileTransferStep`.
  - `MarkConversationReadStep` (read receipt dispatch).

##### C. Blind Multi-Peer 1:1 Channel Resolution Cheat (`ScenarioRunnerService.cs`)
- Fix `ResolveDirectChannelIdAsync` to filter strictly by `c.RemotePeerId == recipient.PublicIdentityId` instead of `convs.FirstOrDefault(c => !c.IsGroup)`.
- Delete the out-of-band `ChannelId.DeterministicForDirect(...)` fallback and throw `ScenarioExecutionException` if no direct channel exists between the specified pair.

##### D. Stubbed Peer Introduction Subsystem (`PersonaNodeFacade.cs`)
- Replace the dummy `DomainResult.Success()` stubs in `IntroducePeersAsync` and `RespondToIntroductionConsentAsync` with real `Percolator.Apps.Chat` introduction commands (`IChatService` / `IntroductionCommands.cs`: `PeerIntroductionConsent`, `IntroductionConsentRequestDto`) and wire reactive introduction consent notifications into `PersonaConversationsTabViewModel`.

##### E. Redundant Profile Capability Side-Channel (`PersonaNodeFacade.cs`)
- Verify `ContactRequestApprovedPayload` reliably installs the recipient's `MailboxCapabilityRecord` (`RoutingToken` + `DeliveryToken`) into `IPeerMailboxRoutingRepository` on the requester, and delete the redundant manual `ShareProfileCapabilityCommand` dispatch from `ApproveInboundRequestAsync`.

##### F. Manual Crypto Engine Instantiation (`PersonaNodeFacade.cs`)
- Replace `new Percolator.Infrastructure.Security.SignalCryptoEngine(...)` in `ReplenishOneTimePreKeysAsync` with `scope.ServiceProvider.GetRequiredService<ICryptoEngine>()`.

##### G. Simulator-Wide Anti-Peeking & Anti-Bypass Sweep + Integration Verification
- Audit `Percolator.Simulator/Features/` (`ScenarioRunnerService.cs`, `PersonaNodeFacade.cs`, `SimulatedPersonaHost.cs`, `SimulatorPresetRunner.cs`) to confirm zero remaining cross-persona memory peeking, zero in-process network bypasses, and zero dead/stubbed code paths.
- Update any affected tests in `Percolator.ApplicationIntegrationTests` and run `dotnet test Percolator.sln`.

#### 2. Files to MODIFY
- `Percolator.Simulator/Features/Scenarios/ScenarioRunnerService.cs`
- `Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs`
- `Percolator.Simulator/Features/PersonaInspector/PersonaConversationsTabViewModel.cs`
- `Percolator.ApplicationIntegrationTests/` (as needed)

#### 3. Acceptance Criteria
- [ ] Zero stubbed assertions (`break; // Passed`), zero silent no-op steps (`Task.Delay(100)`), and zero cross-persona memory peeking or network bypasses remain in `Percolator.Simulator`.
- [ ] All assertions strictly poll and throw `ScenarioAssertionException` on failure or timeout.
- [ ] `ResolveDirectChannelIdAsync` strictly resolves pairwise channels by recipient identity with zero ambiguous fallbacks.
- [ ] Scenarios `02`, `03`, `04`, `05`, `06`, and `08` pass real, non-stubbed assertions over real localhost TLS 1.3 gRPC.
- [ ] `dotnet test Percolator.sln` passes 100%.


