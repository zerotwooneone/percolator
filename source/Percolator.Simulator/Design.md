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

## 4. Greenfield Implementation Plan (SIM-001 through SIM-007)

```mermaid
flowchart TD
    SIM001["SIM-001: Foundation Teardown, R3 Setup, Theme & Platform Abstractions"]
    SIM002["SIM-002: Node Host Decoupling, gRPC Interceptors & Scoped Node Facades"]
    SIM003["SIM-003: Free-Threaded UI State Services & Application DI"]
    SIM004["SIM-004: 4-Pane Workbench Shell, Top Bar, Left Topology Rail & Dialogs"]
    SIM005["SIM-005: Contextual Inspectors (Persona & Exchange) with All Interactive Tabs"]
    SIM006["SIM-006: Telemetry Bottom Dock, Presets, Headless Runner (02-06, 08) & Gate"]
    SIM007["SIM-007: Protocol Fidelity Audit & Eradication of Cheats, Stubs & Bypasses"]

    SIM001 --> SIM002
    SIM002 --> SIM003
    SIM003 --> SIM004
    SIM002 --> SIM004
    SIM004 --> SIM005
    SIM003 --> SIM005
    SIM005 --> SIM006
    SIM003 --> SIM006
    SIM006 --> SIM007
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

      Task<DomainResult> IntroducePeersAsync(ChannelId channelId, PublicIdentityId peerA, PublicIdentityId peerB, CancellationToken ct = default);
      Task<DomainResult> RespondToIntroductionConsentAsync(Guid consentId, bool accept, CancellationToken ct = default);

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

### Ticket `SIM-007` - Protocol Fidelity Audit: Eradication of Harness Cheats, Stubbed Assertions, and Ingress Bypasses

- **Scope**: Conduct a systematic audit and complete remediation of all test harness shortcuts, false-passing assertion stubs, no-op step handlers, cross-peer lookup cheats, and application-layer state-machine bypasses across `Percolator.Simulator`, `Percolator.Application`, and `Percolator.Apps.Chat`.
- **Dependencies**: `SIM-006`.

#### 1. Candidate Bypasses & Cheating Patterns to Research and Remediate

##### A. Harness Assertion Stubs & "Silent-Pass" Invalidation (`Heuristic 12: Semantic Test Assertions`)
- **Location**: `Percolator.Simulator/Features/Scenarios/ScenarioRunnerService.cs` (`ExecuteAssertionAsync`).
- **Technical Problem**: Multiple assertion types in the scenario runner are completely stubbed out or invert their boolean conditions, creating an illusion of 100% scenario pass rates when protocol invariants are completely unverified:
  1. `AssertFileTransferCompletedAssertion`: Hardcoded as `// Passed; break;`. Zero check that bytes were written to disk or sessions reached completion.
  2. `AssertFileIntegrityVerifiedAssertion`: Hardcoded as `// Passed; break;`. Never verifies SHA-256 hash matches source bundle.
  3. `AssertMemberCannotDecryptAssertion` (Forward Secrecy Verification): Hardcoded as `// Passed; break;`. Never verifies that evicted group members fail to decrypt messages sent in higher epochs.
  4. `AssertGroupEpochAssertion`: Hardcoded as `// Passed; break;`. Never queries the local `GroupChannel` or relay `RelayGroupLedger` to assert epoch number matches expectation.
  5. `AssertMessageReadAssertion`, `AssertLogContainsCodeAssertion`, `AssertZeroErrorsAssertion`: All hit empty `// Passed; break;` stubs.
  6. `AssertHostedOpkCountAssertion`: Merely logs an informational entry if `match.OneTimePreKeyCount < a.ExpectedCount`; never throws `ScenarioAssertionException` on count mismatch.
  7. `AssertMailboxQueueDepthAssertion`: Computes queue depth and logs to sink; never asserts or throws if `totalEnvelopes != a.ExpectedDepth`.
  8. `AssertReactionPresentAssertion`: Inverted conditional bug (`if (!reactionFound) { Log("verified"); }`). If the reaction is missing, it logs that it was verified and exits cleanly without throwing!
  9. `AssertMessageEditedAssertion` & `AssertMessageTombstonedAssertion`: If edit or tombstone is NOT found, it logs and exits cleanly without throwing `ScenarioAssertionException`.
  10. `AssertProfileSyncedAssertion`: Calls `GetConversationsAsync` without checking profile display names or avatars; unconditionally emits a success log.
- **Required Invariant**: Every assertion in `ExecuteAssertionAsync` must poll for up to a bounded timeout (e.g., 10–12 seconds), query real local CQRS query services or relay state, and strictly throw `ScenarioAssertionException` with diagnostic details whenever an expectation is unmet.

##### B. Harness Scenario Step Execution No-Ops (`Heuristic 3 & 15: State Machine Integrity`)
- **Location**: `Percolator.Simulator/Features/Scenarios/ScenarioRunnerService.cs` (`ExecuteStepAsync`).
- **Technical Problem**: Eight critical scenario steps are grouped under a graceful fallback branch that simply executes `await Task.Delay(100, ct); break;`:
  - `AcceptFileTransferStep`: The recipient never calls `IFileTransferActionHandler.AcceptTransferAsync`. No transfer session activates, no data pipes open, and no blocks flow. Scenario 08 passes only because this step and its assertions are stubbed!
  - `InjectLateDownloaderStep`: No-op. Never tests mid-stream swarm join or bitfield reconciliation.
  - `PauseFileTransferStep`, `ResumeFileTransferStep`, `CancelFileTransferStep`: No-ops. Transfer session state transitions are unexercised.
  - `DeclineGroupInviteStep`: No-op. Rejection wire response is unexercised.
  - `RenameGroupStep`: No-op. Group metadata mutation and broadcast are unexercised.
  - `MarkConversationReadStep`: No-op. Read receipt dispatch is unexercised.
- **Required Invariant**: All step types in `ScenarioRunnerService` must execute real protocol operations through `IPersonaNodeFacade` / `IExchangeNodeFacade` or be explicitly documented as unsupported with an explicit exception rather than silent sleep no-ops.

##### C. Blind Multi-Peer 1:1 Channel Resolution Cheat in `ResolveDirectChannelIdAsync` (`Heuristic 2 & 4: Actor Boundary & Observer Isolation`)
- **Location**: `Percolator.Simulator/Features/Scenarios/ScenarioRunnerService.cs` (`ResolveDirectChannelIdAsync`).
- **Technical Problem**:
  ```csharp
  var convs = await sender.GetConversationsAsync(ct).ConfigureAwait(false);
  var match = convs.FirstOrDefault(c => !c.IsGroup);
  if (match != null) return match.ChannelId;
  ```
  The lookup indiscriminately selects the **first** non-group conversation belonging to `sender`, completely ignoring whether `c.RemotePeerId == recipient.PublicIdentityId`. In any scenario where a persona has direct channels with multiple peers (e.g., Alice handshaking with Bob AND Charlie), Alice's messages or file transfers intended for Charlie will be sent to Bob's channel! Furthermore, the fallback at line 753 fabricates a deterministic channel ID `ChannelId.DeterministicForDirect(...)` out-of-band if the conversation is not yet found, concealing handshake timing failures.
- **Required Invariant**: `ResolveDirectChannelIdAsync` must filter by `c.RemotePeerId == recipient.PublicIdentityId` and must throw `ScenarioExecutionException` if no direct channel exists between the specified pair.

##### D. Ingress Aggregate Forgery on Profile Capability (`ChatPayloadHandler.cs:199`) (`Heuristic 3: State Machine Integrity`)
- **Location**: `Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs` (lines 196–211).
- **Technical Problem**: When processing an inbound `ProfileCapability` payload, if `directChannel == null`, the handler invokes `DirectChannel.Create(targetChannelId, ..., DirectChannelStatus.Active, relayEndpoint)` and persists it directly to `IChannelRepository`.
- **Architectural Violation**: Direct channels represent mutually authenticated X3DH/Double Ratchet cryptographic relationships and must be created strictly during the handshake completion workflows (`InboundConnectionWorkflow` / `OutboundConnectionWorkflow`). Synthesizing an active direct channel simply because an unauthenticated profile capability payload arrived on the wire bypasses TOFU approval, identity key verification, and initial ratchet initialization.
- **Required Invariant**: Remove inline `DirectChannel.Create` from `ChatPayloadHandler`. If a profile capability arrives for an unknown channel, it must be rejected or cached, never used to forge an active channel aggregate.

##### E. Stubbed Peer Introduction Subsystem in Facade (`Heuristic 3: State Machine Integrity`)
- **Location**: `Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs` (`IntroducePeersAsync`, `RespondToIntroductionConsentAsync`).
- **Technical Problem**: Both methods are dummy stubs returning `Task.FromResult(DomainResult.Success())`. While `Percolator.Apps.Chat` contains full introduction DTOs and repositories (`PeerIntroductionConsent`, `IntroductionConsentRequestDto`), the facade has zero integration with `IChatService` or `IPeerIntroductionConsentRepository`. The UI also lacks the interactive introduction consent banner and flyout required by `Design.md` §5.2.
- **Required Invariant**: Connect `IntroducePeersAsync` to real chat introduction commands and wire reactive introduction consent notifications into `PersonaConversationsTabViewModel`.

##### F. Redundant Profile Capability Side-Channel in Handshake Approval (`Heuristic 11 & 14`)
- **Location**: `Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs` (`ApproveInboundRequestAsync`, lines 318–360).
- **Technical Problem**: Following `workflow.AcceptRequestAsync`, the facade manually constructs and dispatches a `ShareProfileCapabilityCommand` specifically to transport the inviter's `DeliveryToken` to the requester.
- **Architectural Violation**: `ContactRequestApprovedPayload` was enhanced to carry the authenticated `MailboxCapabilityRecord` (RoutingToken + DeliveryToken) directly over the wire during handshake acceptance. Sending a redundant profile capability creates an unnecessary second outbox job and introduces a fragile side-channel dependency.
- **Required Invariant**: Verify that `ContactRequestApprovedPayload` reliably installs the recipient's delivery token into `IPeerMailboxRoutingRepository` on the requester, and remove the redundant manual `ShareProfileCapabilityCommand` dispatch from the facade.

##### G. Manual Crypto Engine Instantiation in `ReplenishOneTimePreKeysAsync` (`Heuristic 1 & 9`)
- **Location**: `Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs` (line 1023).
- **Technical Problem**: News up `new Percolator.Infrastructure.Security.SignalCryptoEngine(...)` with manual options instead of resolving `ICryptoEngine` from the scoped service provider.
- **Required Invariant**: Resolve `ICryptoEngine` directly from `scope.ServiceProvider.GetRequiredService<ICryptoEngine>()`.

##### H. UI Scenario Preset Incomplete Joining Flow (`SimulatorPresetRunner.cs`) (`Heuristic 5: Workflow Parity`)
- **Location**: `Percolator.Simulator/Features/Scenarios/Presets/SimulatorPresetRunner.cs` (`RunGroupV2EpochRotationAsync`).
- **Technical Problem**: Alice creates group `Core Squad` and sends messages in Epoch 1 and Epoch 2, but Bob and Charlie never accept their group invitations. Because group invitations now traverse the wire over pairwise channels, Bob and Charlie remain in pending invite state and never join the group.
- **Required Invariant**: Update `RunGroupV2EpochRotationAsync` so that Bob and Charlie accept their group invitations via `AcceptGroupInviteAsync` before group messages are broadcast.

---

#### 2. Files to MODIFY
- `Percolator.Simulator/Features/Scenarios/ScenarioRunnerService.cs`:
  - Fix inverted and stubbed assertions (`AssertHostedOpkCountAssertion`, `AssertMailboxQueueDepthAssertion`, `AssertReactionPresentAssertion`, `AssertMessageEditedAssertion`, `AssertMessageTombstonedAssertion`, `AssertProfileSyncedAssertion`, `AssertGroupEpochAssertion`, `AssertMemberCannotDecryptAssertion`, `AssertFileTransferCompletedAssertion`, `AssertFileIntegrityVerifiedAssertion`, `AssertMessageReadAssertion`).
  - Implement step handlers (`AcceptFileTransferStep`, `InjectLateDownloaderStep`, `DeclineGroupInviteStep`, `MarkConversationReadStep`).
  - Fix `ResolveDirectChannelIdAsync` to filter strictly by `RemotePeerId == recipient.PublicIdentityId`.
- `Percolator.Apps.Chat/Ingress/ChatPayloadHandler.cs`:
  - Delete inline `DirectChannel.Create` aggregate forgery upon `ProfileCapability` receipt.
- `Percolator.Simulator/Features/Nodes/PersonaNodeFacade.cs`:
  - Implement `IntroducePeersAsync` and `RespondToIntroductionConsentAsync`.
  - Remove redundant `ShareProfileCapabilityCommand` dispatch from `ApproveInboundRequestAsync`.
  - Resolve `ICryptoEngine` from DI in `ReplenishOneTimePreKeysAsync`.
- `Percolator.Simulator/Features/Scenarios/Presets/SimulatorPresetRunner.cs`:
  - Add `AcceptGroupInviteAsync` calls for Bob and Charlie in `RunGroupV2EpochRotationAsync`.

#### 3. Acceptance Criteria
- [ ] Zero stubbed assertions (`break; // Passed`) remain in `ScenarioRunnerService.ExecuteAssertionAsync`.
- [ ] All assertions strictly poll and throw `ScenarioAssertionException` on failure or timeout.
- [ ] Zero inline aggregate forgery (`DirectChannel.Create`) remains in `ChatPayloadHandler`.
- [ ] `ResolveDirectChannelIdAsync` strictly resolves pairwise channels by recipient identity with zero ambiguous fallbacks.
- [ ] Scenarios `02`, `03`, `04`, `05`, `06`, and `08` pass real, non-stubbed assertions with 100% protocol fidelity.


