# Percolator.Simulator — Design Document

**Target Deployable**: `Percolator.Simulator` (.NET 10 Avalonia Desktop & Headless CLI)  
**Related Docs**: [`ui-design.md`](ui-design.md) | MVVM & State Specs: [`ViewModel.spec.md`](../Percolator.Desktop/spec/ViewModel.spec.md), [`UiStateService.spec.md`](../Percolator.Desktop/spec/UiStateService.spec.md), [`R3.spec.md`](../Percolator.Desktop/spec/R3.spec.md), [`View.spec.md`](../Percolator.Desktop/spec/View.spec.md), [`CodeBehind.spec.md`](../Percolator.Desktop/spec/CodeBehind.spec.md)

> [!NOTE] Non-QMS Engineering Tool
> `Percolator.Simulator` is an internal developer workbench and end-to-end protocol test harness. It is **not** part of the formal QMS deliverables and does not carry regulatory traceability tags.

---

## 1. Purpose & Scope

`Percolator.Simulator` is an out-of-process multi-node workbench and headless regression runner that executes the real Percolator stack (`Percolator.Domain`, `Percolator.Application`, `Percolator.Apps.*`, `Percolator.Infrastructure`, and native `Signal.Interop`) across isolated **Sovereign Exchanges (Relays)** and **Pure-Client Personas** over real localhost/LAN TLS 1.3 HTTP/2 gRPC sockets.

- **In Scope**
  - Multi-node lifecycle orchestration for Sovereign Exchanges (Kestrel TLS 1.3 gRPC servers) and Pure-Client Personas (outbound-only clients running real outbox dispatch and mailbox drain loops).
  - Multi-Exchange linking (`0..N` Exchanges per Persona with isolated per-exchange conversations and drain streams).
  - Interactive 4-pane workbench UI ([`ui-design.md`](ui-design.md)): 1:1 PQXDH/Double Ratchet chat, TOFU contact moderation, rich chat actions (replies, edits, reactions, tombstones, disappearing message timers, blind blob attachments), E2E peer introductions, Group V2 epochs & member eviction, P2P swarm file transfer, profile/avatar sync & key rotation, Exchange policy & registration moderation, queue tamper chaos, Virtual Clock advancement, and network fault injection.
  - Real wire-level gRPC telemetry capture and headless `--replay` JSON scenario execution.
- **Out of Scope**
  - Production desktop UI (`Percolator.Desktop`), production SQLCipher unlock ceremonies, direct P2P persona listening ports, mock cryptographic engines, in-memory mock transports, and cross-node memory peeking.

---

## 2. System Architecture

```mermaid
flowchart TB
    subgraph Surfaces["Execution Surfaces"]
        UI["Avalonia 4-Pane Workbench UI"]
        CLI["Headless CLI (--replay)"]
    end

    subgraph Orchestration["Simulator Orchestration"]
        States["Free-Threaded UI State Services\n(Topology, NetworkControl, Telemetry, Toasts)"]
        Runner["ScenarioRunnerService"]
    end

    subgraph Facades["Node Facade Boundary (Zero Container Peeking)"]
        PF["IPersonaNodeFacade"]
        EF["IExchangeNodeFacade"]
    end

    subgraph Nodes["Isolated Node Hosts (Real Percolator Stack + Signal.Interop)"]
        P1["SimulatedPersonaHost (IHost)\nIsolated DI + Fast SQLite\nZero Listening Ports"]
        R1["SimulatedRelayHost (WebApplication)\nIsolated DI + Fast SQLite\nKestrel HTTP/2 TLS 1.3 (5100–5199)"]
    end

    UI --> States
    UI --> Runner
    CLI --> Runner
    States --> PF
    States --> EF
    Runner --> PF
    Runner --> EF
    PF --> P1
    EF --> R1
    P1 <-->|"Real Localhost TLS 1.3 gRPC\n(Wire Interceptors: Chaos + Telemetry)"| R1
```

---

## 3. Architectural Invariants

1. **Host Isolation (Zero RAM Peeking)**
   - Every simulated Exchange and Persona runs in its own isolated `IHost` / `WebApplication` with a dedicated DI container and independent fast unencrypted SQLite database.
   - Coordinators, scenarios, and ViewModels must never resolve another node's `IServiceProvider` or inspect another node's in-memory state. All inter-node communication traverses real gRPC/TLS sockets and Exchange mailboxes.
2. **Pure-Client Personas**
   - Personas never bind listening sockets; they operate strictly as outbound clients (`OutboxDispatchHost` + `DrainScheduler`).
   - Only Sovereign Exchanges bind Kestrel listening ports, leased from the canonical `5100–5199` range via `IPortReservationService`.
3. **Opaque Exchange (Zero-Knowledge Boundary)**
   - Exchange inspectors and read models expose only opaque relay-visible metadata (ciphertext byte lengths, blinded tokens, TTLs, hosted pre-key counts, group ledger epochs) and never decrypt envelopes or resolve Persona display names.
4. **Free-Threaded State & Spec-Compliant MVVM**
   - State shared across multiple ViewModels lives in free-threaded UI State Services (no `Avalonia.Threading` coupling, lock-protected mutations with out-of-lock `ReactiveProperty` publication, deterministic `Dispose()`).
   - ViewModels contain no Avalonia UI types, no `IServiceProvider` injection, marshal UI observations via `.ObserveOnUIThread().AddTo(ref Bag)`, and use compiled XAML bindings.
5. **Dual-Mode Parity**
   - Both the interactive workbench and the headless `--replay` CLI execute protocol flows through the exact same `IPersonaNodeFacade` and `IExchangeNodeFacade` contracts.

---

## 4. Key Subsystems

- **Node Hosts (`SimulatedPersonaHost`, `SimulatedRelayHost`)**: Compose the real production Percolator layers per node with fast unencrypted SQLite (`VaultStorageOptions { UseEncryption = false }`), real `Signal.Interop` native crypto (`ML-KEM-1024`, `X25519`, `Ed25519`, `zkgroup`, `GroupCipher`), and a shared `VirtualClockDateTimeProvider`.
- **Node Facades (`IPersonaNodeFacade`, `IExchangeNodeFacade`)**: Narrow async command/query boundaries that encapsulate each node's internal DI scope and expose domain events as reactive streams.
- **Wire Interception (Network Chaos & Telemetry)**: gRPC client/server interceptors enforce global traffic pause, inject configurable latency/jitter/packet-drop faults, and emit structured `ProtocolTelemetryEvent` records to `IProtocolTelemetryStateService`.
- **Virtual Clock**: Shared controllable `IDateTimeProvider` allowing deterministic testing of disappearing-message expiration, pre-key rotation, and TTL sweeps without real-time waits.
- **Scenario Engine (`ScenarioRunnerService`, `ScenarioCliRunner`)**: Executes declarative JSON scenarios (`Scenarios/*.json`) against live nodes and polls real facade state, logs, and wire telemetry to verify convergence.

---

## 5. Verification Strategy

`Percolator.Simulator` is verified primarily through **clean builds** and **end-to-end real-network scenario execution** rather than mock-heavy unit tests for Views, ViewModels, or thin facades.

### Headless Regression Suite (`--replay`)
On Windows, pass `--framework net10.0-windows10.0.19041.0` when invoking `dotnet run`:

```powershell
dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/02-relayed-stealth-and-chat.json
dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/03-prekey-depletion.json
dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/04-rich-chat-and-virtual-clock.json
dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/05-advanced-chat-and-profiles.json
dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/06-group-chat-and-epochs.json
dotnet run --project source/Percolator.Simulator/Percolator.Simulator.csproj --framework net10.0-windows10.0.19041.0 -- --replay source/Percolator.Simulator/Scenarios/08-swarm-file-transfer.json
```
