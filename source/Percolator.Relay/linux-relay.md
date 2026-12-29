# Percolator.Relay — Dedicated Linux Relay/Exchange Host Implementation Plan

## Refinement Status Gate
- [x] Lens 1: Scope & Feature Slice Framing (Status: Approved)
- [x] Lens 2: Onion Architecture & Primitive Obsession (Status: Approved)
- [x] Lens 3: Threat Modeling & Security Posture (Status: Approved)
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design (Status: Approved)
- [x] Lens 5: Cross-Layer Infrastructure Alignment (Status: Approved)
- [x] Implementation Gate: UNLOCKED (Lenses 1-5 Approved)

---

## 0. Context

`Percolator.Relay` is a new `net10.0` console deployable: a standalone, Linux-only,
Docker-deployed multi-tenant relay/exchange host. It stores no personas, has no
SQLCipher vault, and holds zero private key material at rest — operational state
lives in PostgreSQL via `Percolator.Infrastructure.Postgres`, root secrets arrive
as deployment-mounted files via `RelaySecretsOptions` / `AddConfigFileRelaySecrets`.

Existing composition assets this host wires together:

- `AddPercolatorRelayServer(relayIdentityId)` — endpoint registration
  (`AuthenticatedRelayEndpoint`, `UnauthenticatedDeliveryEndpoint`,
  `AnonymousGroupRelayEndpoint`, `ExchangeSwarmTrackerEndpoint`,
  `ExchangeTransferPipeEndpoint`), notification broker, zkgroup engines.
- `AddPercolatorRelayPostgresPersistence(PostgresRelayStorageOptions)` — pooled
  `PercolatorRelayDbContext` factory, all `Postgres*` port adapters,
  `IRelayDatabaseMigrator`, and the three hosted pruners
  (`RelayPreKeyDirectoryPruner`, `RelayProfileSlotPruner`,
  `RelayQueuedEnvelopePruner`).
- `AddConfigFileRelaySecrets(RelaySecretsOptions)` — Ed25519 signing pair +
  zkgroup `ServerSecretParams` from mounted files.
- `KestrelPeerTransportServer` — TLS 1.3 HTTP/2 gRPC listener with
  `ITransportCertificateProvider` (ephemeral per-startup cert, per
  `SYS-MUTUAL-AUTHENTICATED-WIRE-TRANSPORT`).
- `UdpStunResponderService` — stateless RFC 5389 STUN binding responder.
- `LocalFileChunkStore` (`ILocalChunkStore`) — bounded blind blob store used by
  `UnauthenticatedDeliveryEndpoint`.
- `InMemoryEventBus`, `InMemoryAuthenticatedMemberRateLimiter`,
  `RelayHostingPolicyHolder`, `ExchangeRegistrationModerationService`,
  `SignalCryptoEngine`.

### 0.1 Public Surface Contract

`Percolator.Relay` exposes **zero public .NET API surface**: every type in the
assembly is `internal`, with `InternalsVisibleTo` reserved for its test project.
The external surface is strictly:

- the CLI verb contract (`serve` default; `admin registrations list|approve|
  reject|block`) — argv shape, stdout/stderr content, and exit codes;
- `PERCOLATOR_RELAY__*` environment variables; and
- mounted file paths (secret files, blob-store root, dev TLS certs).

---

## 1. Scope & Architectural Boundaries

### 1.1 In-Scope Capabilities

1. **`serve` host bootstrap** (`net10.0`, linux-x64 only), in two phases:
   - *Phase 1 (pre-DI):* bind `PERCOLATOR_RELAY__*` env vars into typed options
     and run fail-closed validation — no socket binds, no DB touch, no secret
     reads beyond existence checks. Required because
     `AddPercolatorRelayPostgresPersistence(options)` and
     `AddConfigFileRelaySecrets(options)` consume options at DI-registration
     time, before a service provider exists.
   - *Phase 2 (post-DI):* `RelayStartupWorkflow` ordered steps —
     `ApplyMigrationsStep` → `StartHostedServicesStep` → `ResolveRelayIdentityStep` →
     `StartStunResponderStep` → `StartTransportStep` — followed by blocking on
     SIGTERM/SIGINT, then `RelayShutdownWorkflow` reverse-order teardown
     (stop gRPC transport → stop STUN → stop hosted pruners → dispose DB pool).
     A failure in any startup step after sockets have bound rolls back already-
     started components in reverse order before the process exits non-zero.
2. **Full Exchange surface** (`RelayFeatureFlags.All`): authenticated mailbox
   (enqueue/drain), unauthenticated delivery + blob store, hosted pre-keys,
   profiles, anonymous group relay, swarm tracker, transfer pipe, and the UDP
   STUN binding responder.
3. **PostgreSQL operational persistence** via
   `AddPercolatorRelayPostgresPersistence`; `IRelayDatabaseMigrator.MigrateAsync`
   runs inside `ApplyMigrationsStep` before the transport binds (config-gated,
   default on).
4. **Deployment-mounted root secrets** via `AddConfigFileRelaySecrets`;
   `ExpectedRelayIdentityId` pin supported; canonical `PublicIdentityId` derived
   from the signing public key at startup.
5. **Operator moderation channel**: an `admin` verb in the same binary —
   `admin registrations list|approve|reject|block` — running a **DB-only
   composition**: it builds only the Postgres persistence slice
   (`AddPercolatorRelayPostgresPersistence` minus hosted services) +
   `IExchangeRegistrationModerationService`. It runs **no migrations**, binds
   **no STUN or gRPC sockets**, starts **no background pruners**, and requires
   **no signing/zkgroup root-secret files** — the relay's `PublicIdentityId`
   is supplied to `admin` via `PERCOLATOR_RELAY__RELAYIDENTITYID`, never by
   reading the private signing key. Safe because decisions are
   DB-latched (D-2) and `AuthenticatedRelayEndpoint` re-reads
   `PendingMailboxRegistration.Status` on each applicant attempt. Invoked via
   `docker exec` / `docker compose run`. Default `RegistrationStrategy` is
   `ApprovalRequired` (host-managed posture), configurable.
6. **Bounded blind blob store** on a mounted volume: `LocalFileChunkStore`
   rooted at a configured path; the volume keeps the bounded quota durable
   across restarts.
7. **Env-var-only configuration** (`PERCOLATOR_RELAY__*`) — *except secret
   material, which is always file-mounted*: the Postgres password is read from
   `PERCOLATOR_RELAY__POSTGRES__PASSWORDFILE` (a mounted file path, contents
   loaded into `PostgresRelayStorageOptions.Password` during Phase 1, buffer
   zeroized); an inline `PASSWORD` env var is not supported. Same boundary as
   `RelaySecretsOptions` — no secret material ever transits an env var.
   Fail-closed validation completes before any socket binds.
8. **Container packaging**: multi-stage `Dockerfile` (SDK build → glibc
   runtime, required for vendored `libsignal_shim.so`), non-root user,
   `.dockerignore`, and a dev `docker-compose.yml`. Because
   `PostgresRelayStorageOptions` fails closed on `SslMode.Disable` for any
   non-loopback host, the dev `postgres` service is provisioned **with TLS
   enabled** (self-signed server certificate generated by a compose init step /
   setup script and mounted into the postgres container), so the relay's
   `SslMode.Require` path is exercised end-to-end — `SslMode.Disable` is never
   used. Optionally, `127.0.0.1:5432` is published for running the relay binary
   directly on the WSL host during dev, where `AllowInsecureLoopback`
   legitimately applies. Production Postgres is external/managed — the compose
   stack is a dev convenience.

### 1.2 Explicit Non-Goals

- **No personas, no vault**: no `PercolatorDbContext`, no SQLCipher, no
  reference to `Percolator.Infrastructure.Sqlite` or
  `Percolator.Infrastructure.Windows`.
- **No private key material in Postgres** (`INV-PG-OPERATIONAL-SCHEMA-ONLY`):
  secrets arrive only via mounted files.
- **No multi-instance fanout**: `InMemoryMailboxNotificationBroker` is
  in-process; a Postgres `LISTEN/NOTIFY` broker and horizontal replicas are
  deferred (recorded out of scope at D-8).
- **No persistent TLS identity**: the transport certificate is ephemeral
  per-startup (`SYS-MUTUAL-AUTHENTICATED-WIRE-TRANSPORT`); stable identity is
  the protocol-layer Ed25519 signing key.
- **No metrics/OTel/health endpoints**: stdout structured logging only —
  the aggregate-only `RelayOpsSummaryLogger` (§3.8 H-6) is the sole
  observability surface.
- **No operator UI**: moderation is CLI-only.
- **No behavioral changes** to `Percolator.Domain` / `Percolator.Application` /
  `Percolator.Infrastructure*`: the host composes existing ports and adapters.
  The *only* sanctioned edits in those assemblies are additive, non-behavioral
  shared pieces — no port signature, schema, or endpoint behavior changes:
  - H-1 (`PeerTransportServerOptions` bounds consumed by
    `KestrelPeerTransportServer`) and H-2 (`AddPooledDbContextFactory`) from
    §3.8;
  - the framework-agnostic relay **lifecycle workflow engine + shared steps**
    in `Percolator.Application/Hosting/` (§2.2) — it replaces the parallel
    hand-rolled boot sequences in `TestRelayServer`, `SimulatedRelayHost`,
    and the Desktop embedded exchange;
  - shared `RelayIdentityPin` + fail-closed identity verification
    (`Percolator.Application/Hosting/`, §2.2);
  - shared `IBlobRootInitializer` port (`Percolator.Application`) +
    `FileSystemBlobRootInitializer` (`Percolator.Infrastructure`, next to
    `LocalFileChunkStore`) — the `.percolator-part` orphan sweep serves the
    Desktop's chunk store too (§2.5);
  - shared `IRelayOpsSnapshot` port (`Percolator.Application/Hosting/`) +
    its `Percolator.Infrastructure` provider (§3.8 H-6) — strictly coarse
    aggregate counters, zero PII dimensions;
  - shared privacy **log-clamping extension** in `Percolator.Infrastructure`
    (§3.6) applied on the outer host **and** inside
    `KestrelPeerTransportServer.StartAsync`'s inner `WebApplication` — so
    Desktop's embedded exchange inherits the same logging floor;
  - `TestRelayServer` is refactored to boot through the real shared
    workflow (§4) — test-harness change, no production behavior.
  Any other host-side glue lives in `Percolator.Relay` as `internal` types.
- **No Windows support** for this deployable.

### 1.3 Hexagonal Layers with Per-Layer Feature Slices (Lens 1 framing)

The host follows strict DDD hexagonal layering; slices live *inside* each layer
and are grouped by verb/feature — never by technical bucket. `Program.cs` is a
thin root dispatcher (`serve` default vs `admin` verb — argv split and
exit-code mapping only). Everything is `internal` (see §0.1).

- `Domain/` — host-local value objects only (e.g., `CliVerb`,
  `ServeBindEndpoint`, `SecretFilePath`, moderation-target identity); zero
  references to transport, storage, or config frameworks. The shared core
  domain (`Percolator.Domain`) is untouched.
- `Application/Serve/` — only the **relay-local** lifecycle step
  `StartHostedServicesStep` (starts the Generic-Host pruner
  `IHostedService`s via the relay-local `IHostLifetimePort`). The framework-
  agnostic lifecycle engine — `IRelayLifecycleStep`, `ILifecycleHandle`,
  `RelayLifecycleContext`, `RelayStartupWorkflow`, `RelayShutdownWorkflow`,
  `IStunResponderPort`, and the shared steps (`ApplyMigrationsStep`,
  `ResolveRelayIdentityStep`, `StartStunResponderStep`, `StartTransportStep`)
  — lives in **`Percolator.Application/Hosting/`**, shared with
  `TestRelayServer`, `SimulatedRelayHost`, and the Desktop embedded
  exchange. The gRPC listener is driven via
  `IPeerTransportServer.StartAsync(bind, port)` so the configured port is
  honored — `IHostedService.StartAsync` would bind an ephemeral port.
- ~~`Application/Moderation/`~~ — **removed**: `IExchangeRegistrationModerationService`
  already exists in `Percolator.Application.Hosting` with
  `GetPendingRegistrationsAsync` / `ApproveAsync` / `RejectAsync` /
  `BlockAsync` returning `DomainResult` — a wrapping use case would be a
  redundant 3-arm switch. The CLI adapter calls the service directly (the
  `ModerationDecision` → method dispatch lives in `Adapters/Cli/`).
- `Adapters/Cli/` *(driving)* — `serve`/`admin` argv parsing,
  `DomainResult`-to-exit-code mapping, stdout/stderr rendering. No business
  logic.
- `Adapters/Environment/` *(driven/config)* — `PERCOLATOR_RELAY__*` env-var
  binding into typed options (`PostgresEnvBinder` incl. `PASSWORDFILE`
  loading, `ServeEnvBinder`, `AdminEnvBinder`) and fail-closed
  validation returning `DomainResult`. The only piece both verbs share is the
  `PostgresEnvBinder` inside this slice.
- `Adapters/Hosting/` *(driven/runtime)* — `GenericHostLifetimeAdapter`
  only: wraps the Generic Host `IHost` (which runs the pruner
  `IHostedService`s) as the relay-local `IHostLifetimePort`. The
  `IStunResponderPort` adapter (`StunResponderAdapter` over the concrete
  `UdpStunResponderService`) lives in shared `Percolator.Infrastructure`
  so `TestRelayServer`/Desktop realize the same port.
- `Composition/` — `ServeComposition` (serve DI wiring:
  `AddPercolatorRelayServer`, `AddPercolatorRelayPostgresPersistence`,
  `AddConfigFileRelaySecrets`, `InMemoryEventBus`,
  `InMemoryTransportCertificateProvider`, `SignalCryptoEngine`,
  `LocalFileChunkStore`, `InMemoryAuthenticatedMemberRateLimiter`,
  `RelayHostingPolicyHolder`, `IExchangeRegistrationModerationService`,
  pruners) and `AdminComposition` (DB-only slice — see §1.1 #5), plus the thin
  `Program.cs` root.
- `Deploy/` — `Dockerfile`, `.dockerignore`, `docker-compose.yml`, dev
  postgres TLS init assets, deploy notes (non-C# artifacts).

### 1.4 Excised Speculative Complexity (explicitly rejected for v1)

- Postgres `LISTEN/NOTIFY` notification broker (multi-instance fanout).
- Persistent/HA TLS certificate or cert rotation machinery.
- A gRPC admin endpoint exposed on the network (CLI-on-DB is sufficient; a
  network admin surface would add an attack vector with zero benefit).
- Metrics, tracing, structured health endpoints, dashboards.
- Horizontal scaling, leader election, distributed locking.
- A monolithic cross-verb `RelayHostOptions` (rejected: couples `admin` to
  serve-only concerns like STUN, secrets, and blob config).

---

## 2. Vertical Feature Slice Architecture

All host code sits inside the hexagonal layers framed in §1.3. Shared kernel
types are **reused, never re-wrapped**: `PublicIdentityId`, `PortNumber`,
`RelayEndpoint`, `RelayHostingPolicy`, `RelayFeatureFlags`,
`RelayRegistrationStrategy`, `RegistrationModerationStatus`,
`PendingMailboxRegistration`, `DomainResult`/`DomainResult<T>` come from
`Percolator.Domain`/`Percolator.Domain.Kernel`/`Percolator.Application` as-is.
(Note: `PortNumber` is pre-existing shared code exposing cast operators — it is
reused verbatim; the no-cast-operator rule below applies to *new* host VOs.)

### 2.1 `Domain/` — host-local value objects, enums & error codes

Zero dependencies on transport, storage, DI, OS APIs, or config frameworks —
**pure syntactic validation only, zero I/O**. All types `internal`.
Construction only via `Parse`/`Create` factories returning `DomainResult<T>` —
**no `implicit`/`explicit` operators, no public ctors taking naked primitives,
access via named properties only.**

- `CliVerb` — closed discriminated set (records, not nullable doublets):
  `ServeCliVerb` | `ListRegistrationsCliVerb` |
  `DecideRegistrationCliVerb(ModerationDecision, PublicIdentityId Applicant)`.
  A bare `admin`, missing applicant, or unknown argv is a `DomainResult`
  parse failure, never a `null`.
- `ModerationDecision` — `enum { Approve, Reject, Block }` — `ListPending` is
  unrepresentable at the decide-call boundary by construction.
- `RelayIdentityPin` — **shared** in `Percolator.Application/Hosting/`:
  discriminated record `Unpinned` | `Pinned(PublicIdentityId)`; replaces a
  nullable `PublicIdentityId?` pin. Desktop, `TestRelayServer`, and this
  host enforce the exact same identity gate (§2.2).
- `MountedFilePath` — deployment-mounted file path: rooted, non-empty —
  syntactic validation only; readability/existence I/O lives in
  `Adapters/Environment/`. Named `Path` property; no casts.
- `WritableDirectoryPath` — blob/chunk root: rooted, non-empty; `EnsureCreated`
  is the only side effect, confined to the environment adapter.
- `ServeBindEndpoint` — `{ IPAddress Address; PortNumber Port }`; `Parse`
  requires an explicit port (rejects 0 — serving binds a configured port, not
  ephemeral). Relay-local: `ServeComposition` unpacks `.Address`/`.Port`
  into `StartTransportStep`'s kernel-typed parameters (§2.2 cross-assembly
  rule); the shared step itself must accept port `0` for harness/Desktop.
- `StartupMigrationPolicy` — `enum { ApplyMigrations, SkipMigrations }`;
  replaces any boolean `RunMigrations` flag. Relay-local: gates whether
  `ServeComposition` includes `ApplyMigrationsStep` in the step list —
  never a parameter of the shared step (§2.2 cross-assembly rule).
- `RelayHostErrorCodes` — `static` closed set of `DomainError.Code` constants
  the host emits: `USAGE_ERROR`, `CONFIG_MISSING`, `CONFIG_INVALID`,
  `SECRET_FILE_UNREADABLE`, `DB_UNREACHABLE`, `STARTUP_FAILED`. These (plus
  existing kernel codes) are the *only* codes `ExitCodeMapper` understands.

### 2.2 Shared lifecycle engine — `Percolator.Application/Hosting/` (pure, `DomainResult`)

The framework-agnostic engine is a **new shared piece** (see §1.2): it
replaces the parallel hand-rolled boot sequences in `TestRelayServer`,
`SimulatedRelayHost`, the Desktop embedded exchange, and this host —
one implementation, one ordering contract, verified by
`Percolator.ApplicationIntegrationTests`. No `IServiceProvider`, no `IHost`,
no concrete infrastructure types — every collaborator is an injected port.

- Shared lifecycle ports/types in `Percolator.Application/Hosting/`:
  - `IStunResponderPort` — `StartAsync`/`StopAsync`/`BoundEndpoint` around
    the concrete `UdpStunResponderService` (adapter in
    `Percolator.Infrastructure` — `StunResponderAdapter` — so all consumers
    realize the same port).
  - `ILifecycleHandle` — `Task StopAsync(CancellationToken)`; a started
    component's stoppable token.
  - `RelayIdentityPin` — `Unpinned` | `Pinned(PublicIdentityId)`.
  - `VerifyRelayIdentity` — the shared fail-closed check: re-derive the
    identity from `IRelaySigningKeyProvider` key material and compare with
    the expected/composed identity → `DomainResult.Failure` on mismatch.
    (Same contract `RelaySecretsOptions.ExpectedRelayIdentityId` enforces
    at options-validation time — one semantic, two enforcement points.)
- `IRelayLifecycleStep` — `string Name { get; }` +
  `Task<DomainResult> ExecuteAsync(RelayLifecycleContext, CancellationToken)`;
  each step receives its exact ports via **constructor injection** and pushes
  an `ILifecycleHandle` onto `RelayLifecycleContext.StartedComponents` on
  success. (Named `RelayLifecycleContext`, not `ServeRuntimeContext` — it is
  shared across hosts, not tied to the `serve` verb.)
- `RelayLifecycleContext` — `StartedComponents` (`Stack<ILifecycleHandle>`)
  only. **No `IServiceProvider` — no service locator; no options bundle.**
- `RelayStartupWorkflow` / `RelayShutdownWorkflow` — execute an ordered step
  list supplied by the composition; failure at step N pops already-pushed
  handles in reverse (partial-start rollback); shutdown pops in reverse with
  best-effort fault tolerance (a teardown fault is logged, unwind continues).
- **Cross-assembly rule:** shared steps take only `Percolator.*`-public
  types — never `Percolator.Relay`-`internal` VOs. Relay-local VOs
  (`ServeBindEndpoint`, `StartupMigrationPolicy`) are unpacked/enforced at
  the relay's config boundary and passed in as kernel types.
- Shared steps (composition chooses inclusion — the Sqlite harness omits
  `ApplyMigrationsStep`):
  1. `ApplyMigrationsStep(IRelayDatabaseMigrator)` — runs **before** the
     generic host starts so hosted pruners never touch an unmigrated
     schema. `SkipMigrations` is expressed by **omitting the step** from the
     composition's list — the `StartupMigrationPolicy` VO stays relay-local
     and gates inclusion at `ServeComposition`, it is not a step parameter.
  2. `ResolveRelayIdentityStep(IRelaySigningKeyProvider,
     IRelayServerSecretParamsProvider, RelayIdentityPin pin)` — takes the
     shared `RelayIdentityPin` VO directly (not a bare `PublicIdentityId`):
     the shared `VerifyRelayIdentity` gate re-derives the identity from the
     live key material and fails closed on any `Pinned` mismatch. The
     `IRelayServerSecretParamsProvider` is injected so the step also
     eagerly validates the zkgroup `ServerSecretParams` at startup — a
     corrupt/mismatched params file aborts boot before sockets bind.
  3. `StartStunResponderStep(IStunResponderPort)`.
  4. `StartTransportStep(IPeerTransportServer, IPAddress bindAddress,
     PortNumber? preferredPort)` — mirrors `IPeerTransportServer.StartAsync`
     verbatim (`bindAddress`, `preferredPort`); **`preferredPort` may be
     null/ephemeral for `TestRelayServer` and Desktop** — the `port != 0`
     enforcement stays inside the relay-local `ServeBindEndpoint` VO at the
     relay's config boundary, not in the shared step.
- **Relay-local step** (`Percolator.Relay/Application/Serve/`):
  `StartHostedServicesStep(IHostLifetimePort)` — starts the generic host
  that runs the pruner `IHostedService`s. `IHostLifetimePort` stays
  relay-local (Generic-Host-specific); its `GenericHostLifetimeAdapter`
  impl lives in `Adapters/Hosting/`.
- This host's ordered list: `ApplyMigrationsStep` → `StartHostedServicesStep`
  → `ResolveRelayIdentityStep` → `StartStunResponderStep` → `StartTransportStep`.
  Failure after sockets bound rolls back in reverse; exit
  `HostExitCode.StartupFailed`.

### 2.3 `Adapters/Cli/` moderation dispatch (no wrapping use case)

`IExchangeRegistrationModerationService` (`Percolator.Application.Hosting`)
already exposes `GetPendingRegistrationsAsync` / `ApproveAsync` /
`RejectAsync` / `BlockAsync` → `DomainResult`. The `admin` verb calls it
**directly** — `Adapters/Cli/` maps `ListRegistrationsCliVerb` →
`GetPendingRegistrationsAsync(relayId)` and `DecideRegistrationCliVerb` →
the matching `Approve|Reject|BlockAsync` call (a 3-arm dispatch on
`ModerationDecision`, adapter code, not an Application use case).

### 2.4 `Adapters/Cli/` — driving adapter (no business logic)

- `HostExitCode` — `enum { Success=0, UsageError=2, ConfigurationError=3,
  SecretLoadError=4, DatabaseUnreachable=5, StartupFailed=6 }`; an OS/CLI
  adapter concern (not a `Domain/` concept).
- `CliVerbParser.Parse(string[] argv) → DomainResult<CliVerb>`; failures use
  `RelayHostErrorCodes.USAGE_ERROR`.
- `ConsoleModerationRenderer` — renders `PendingMailboxRegistration` public
  fields to stdout; writes errors to stderr.
- `ModerationDispatch` — maps `CliVerb` → the matching
  `IExchangeRegistrationModerationService` call (§2.3); returns the
  service's `DomainResult` verbatim.
- `ExitCodeMapper.Map(DomainResult) → int` — maps the closed set of
  `DomainError.Code` values (`RelayHostErrorCodes` + known kernel codes) to
  `HostExitCode`; success always maps to `HostExitCode.Success`. Never
  inspects `Error.Description` strings.

### 2.5 `Adapters/Environment/` — driven config adapter

- `IEnvVarSource` — adapter-internal read seam (never an Application port):
  `EnvVarLookupResult Get(string name)` returning the discriminated
  `EnvVarPresent(string Value)` | `EnvVarAbsent` — no `bool`+nullable-`out`
  pattern. `SystemEnvVarSource` wraps `Environment.GetEnvironmentVariable`;
  tests substitute a dictionary-backed source.
- `SecretFileReader` — owns all mounted-file I/O: existence + readability
  checks (`MountedFilePath` stays pure), raw-vs-base64 loading where needed,
  and `PASSWORDFILE` contents → `PostgresRelayStorageOptions.Password` with
  the file buffer zeroized immediately.
- `PostgresEnvBinder.Bind(IEnvVarSource, SecretFileReader) →
  DomainResult<PostgresRelayStorageOptions>` — `HOST/PORT/DATABASE/USERNAME/
  MAXPOOLSIZE/COMMANDTIMEOUT/CONNECTTIMEOUT/SSLMODE` + `PASSWORDFILE`.
  All bounds are validated **up front in the binder** — each failure returns
  `DomainResult.Failure` with a `RelayHostErrorCodes` code; binders do not
  rely on `PostgresRelayStorageOptions.Validate()` throwing for control flow
  (it still runs inside `AddPercolatorRelayPostgresPersistence` as a
  defense-in-depth backstop).
- `ServeEnvBinder.Bind(IEnvVarSource, SecretFileReader) →
  DomainResult<ServeBundle>` — serves only: `ServeBindEndpoint`,
  `UdpStunResponderOptions`, `RelaySecretsOptions` paths,
  `RelayHostingPolicy` (strategy/quota/TTL/feature flags),
  `AuthenticatedMemberRateLimiterOptions`, the relay-local
  `TransportLimits` VO (the §3.8 H-1 connection/HTTP-2 bounds — unpacked
  onto `PeerTransportServerOptions` at composition, §6 T3A), blob
  `WritableDirectoryPath`, `StartupMigrationPolicy`, `RelayIdentityPin`.
- `AdminEnvBinder.Bind(IEnvVarSource, SecretFileReader) →
  DomainResult<AdminBundle>` — admin only: `PostgresEnvBinder` output +
  `RELAYIDENTITYID` → `PublicIdentityId`. Shared piece between verbs is
  `PostgresEnvBinder` + `SecretFileReader` alone.

### 2.6 `Composition/` — composition roots + thin entry point

- `ServeComposition.Compose(HostApplicationBuilder, ServeBundle) → IHost` —
  all serve registrations (`AddPercolatorRelayServer(derivedIdentity)`,
  `AddPercolatorRelayPostgresPersistence`, `AddConfigFileRelaySecrets`,
  `InMemoryEventBus` as `IEventBus`/`IEventPublisher`/`IEventSubscriber`,
  `InMemoryTransportCertificateProvider`, `SignalCryptoEngine` as
  `ICryptoEngine`, `LocalFileChunkStore` as `ILocalChunkStore`,
  `InMemoryAuthenticatedMemberRateLimiter` + options,
  `RelayHostingPolicyHolder` as `IRelayHostingPolicyProvider`,
  `ExchangeRegistrationModerationService` as
  `IExchangeRegistrationModerationService`, `UdpStunResponderService` +
  `IUdpStunEndpointProvider`, `TimeProvider.System`, `IDateTimeProvider`,
  `RelayAciProofOfPossessionService`, `SystemDateTimeProvider`,
  `KestrelPeerTransportServer` singleton, `FileSystemBlobRootInitializer` +
  `RelayOpsSnapshotProvider` + `StunResponderAdapter` (shared
  `Percolator.Infrastructure` implementations), the relay-local
  `GenericHostLifetimeAdapter` → `IHostLifetimePort`, and the ordered
  `IRelayLifecycleStep` list (shared steps + the relay-local
  `StartHostedServicesStep`).
  `IngressFilterService` is **deliberately absent**: it serves the
  client-side `InboundIngressPipeline`/`HandshakeResponder` (registered by
  `InfrastructureServiceCollectionExtensions` for persona hosts) — no relay
  endpoint consumes it.
- `AdminComposition.BuildProvider(AdminBundle) → ServiceProvider` — Postgres
  persistence slice **without** hosted pruners +
  `IExchangeRegistrationModerationService` only.
- `Program` — `CliVerbParser` → dispatch → `DomainResult` → `ExitCodeMapper`.

### 2.7 Primitive-obsession / flag / cast audit checklist

- No `bool` parameters or `Task<bool>` returns anywhere in host types —
  mode switches are enums (`StartupMigrationPolicy`, `ModerationDecision`,
  existing `RelayRegistrationStrategy`, `RelayFeatureFlags`,
  `RegistrationModerationStatus`).
- No nullable doublets: mutually exclusive states are separate record types
  (`ListRegistrationsCliVerb` vs `DecideRegistrationCliVerb`,
  `RelayIdentityPin.Unpinned` vs `.Pinned`), never paired nullable fields.
- Zero naked `byte[]` or `Guid` crosses any host port or options signature —
  the `PASSWORDFILE` raw `byte[]` buffer is strictly local to
  `SecretFileReader` and zeroized immediately after the password string is
  materialized; identity uses `PublicIdentityId`, files use `MountedFilePath`.
- No implicit/explicit cast operators on any new VO — `Parse`/`Create` +
  named properties only.
- Env-var names are `const` keys owned by each binder — no stringly-typed
  lookups outside `Adapters/Environment/`.
- `Percolator.Domain`, `Percolator.Application`, `Percolator.Infrastructure*`
  aggregates/ports are untouched — zero domain pollution.

---

## 3. Threat Model & Privacy Invariants

### 3.1 Assets & Trust Boundaries

- **Assets:** the relay Ed25519 signing private key; zkgroup
  `ServerSecretParams`; the Postgres password; queued ciphertext envelopes +
  routing metadata (tokens, timestamps, sizes); hosted pre-key public
  bundles; RAM-only swarm presence; the operator's registration decisions.
- **Trust boundaries:** (a) arbitrary internet clients → TLS 1.3 gRPC and UDP
  STUN listeners; (b) host → Postgres link (`SslMode.Require`); (c) mounted
  filesystem (secret files, blob root); (d) operator channel (`docker exec`
  `admin` verb); (e) image build supply chain.

### 3.2 Protocol Parity (inherited Signal-grade invariants — host must not weaken)

- **Untrusted relay posture:** the relay handles only sealed ciphertext
  envelopes and routing tokens — no plaintext payloads, zero online/offline
  presence tracking, zero activity leases (`SYS-BLINDED-RELAY-ENVELOPES`).
- **Zero private key material at rest in Postgres**
  (`INV-PG-OPERATIONAL-SCHEMA-ONLY`): the 13-table schema is operational
  state only; `DrainToken` persists as a SHA-256 digest (D-3); decisions are
  latched and cannot be re-opened (D-2).
- **Ephemeral transport cert:** TLS certificate is generated per startup —
  cert theft yields nothing durable; authentication lives at the protocol
  layer via the Ed25519 signing key (`SYS-MUTUAL-AUTHENTICATED-WIRE-TRANSPORT`).

### 3.3 Resource Starvation Defenses (existing surfaces — composed, not modified)

- `RelayHostingPolicy` ceilings: `MaxMailboxes` (1024), `MaxMailboxBytes`
  (64 MiB), `MaxOneTimePreKeysPerIdentity` (100), `EnvelopeTtl` (14 d) — all
  env-tunable; physical TTL enforcement by the three hosted pruners.
- Exchange ceilings: `MaxActiveSwarms` 256 / `MaxPeersPerSwarm` 64 /
  `SwarmPeerEntryTtl` 5 min (RAM-only, no disk leak); `MaxConcurrentPipes` 16 /
  `MaxBytesPerSecondPerPipe` 10 MiB / `MaxBytesPerSession` 2 GiB /
  `PipeIdleTimeout` 60 s — the transfer pipe is opt-in, mutually
  authenticated TLS 1.3, zero-disk.
- `InMemoryAuthenticatedMemberRateLimiter` +
  `AuthenticatedMemberRateLimiterOptions` on the authenticated-member surface
  (per-member timestamp tables keyed by authenticated identity — cardinality
  bounded by `MaxMailboxes`; unauthenticated endpoints are gated by
  delivery/group-send tokens and capability-store quota checks — no
  unauthenticated request writes state without a valid token).
- Live-push is OOM-safe by construction: each subscriber channel is
  `BoundedChannel(256)` and the broker `TryWrite`s — a stalled drain client
  drops only its *live copy*; the durable queued envelope still arrives on
  the next connect's initial replay. `InMemoryEventBus` fault channel is
  bounded (1000, `DropOldest`).
- STUN responder: `MaxRequestsPerSecondPerIp` (60) and
  `MaxTrackedRateLimitIps` (4096); binding responses ≤ 44 bytes — no UDP
  amplification vector.
- Atomic one-time-prekey dequeue via `DELETE … RETURNING` with
  `FOR UPDATE SKIP LOCKED` (`DEP-INFRA-PREKEY-AVAILABILITY`) — concurrent
  fetches can never dispense the same OPK twice, and contending fetches
  skip rather than serialize.
- Blob store: 100 MB single-blob ceiling + 5 GB root quota
  (`DEP-INFRA-LOCAL-BLOB-STORE`); canonical-root containment + atomic
  `.percolator-part` staging (`DEP-INFRA-PORTABLE-FILE-STORAGE`).

### 3.4 Hard Admission & Anti-Impersonation

- `RegistrationStrategy = ApprovalRequired` by default: applicants stage as
  `PendingApproval`; `Rejected`/`Blocked` decisions are latched.
  `AutoApproveLocalhost` defaults to **false** on this host (loopback
  auto-approval is meaningless across container boundaries and would be a
  footgun on a shared host).
- **Pending-registration flooding (open gap — see §3.8 P-3):** staged
  `PendingApproval` rows currently have **no cap or TTL** — an
  unauthenticated applicant could bloat the table. Bound is tracked as a
  prerequisite (policy `MaxPendingRegistrations` or a TTL prune on the
  pending-registration store).
- ACI proof-of-possession (`RelayAciProofOfPossessionService`) and active
  Signed PreKey requirements gate pre-key directory admission;
  `payload.SenderId == context.SenderIdentityId` enforcement is inherited
  from the endpoints (unchanged).
- Fail-closed identity: `RelaySecretsOptions.Validate()` at composition;
  `RelayIdentityPin` support; `ResolveRelayIdentityStep` re-derives the
  identity from live key material and refuses to serve on mismatch.

### 3.5 Route & Metadata Privacy

- Envelopes route on tokens, not addresses — the relay learns routing
  metadata (timing/size/token) but no sender identity beyond what the
  protocol already exposes to relays.
- Blind blob store is content-addressed ciphertext — the operator cannot read
  stored payloads.
- STUN returns only the requester's own reflexive address (RFC 5389) — no
  third-party peer-IP disclosure.

### 3.6 Host-Specific Hardening

- **Secrets boundary:** all secret material arrives via mounted files —
  mode `0400` preferred (read-only; `0600` acceptable), or Docker secrets.
  `SecretFileReader` **fails closed on Linux when a secret file is group- or
  world-readable** (`mode & 0o077 != 0`), preventing accidental world-readable
  mounts. **Zero secrets via env vars or argv.** `PASSWORDFILE` contents are
  read once, the file buffer zeroized, and the password then lives only
  inside `PostgresRelayStorageOptions` (whose `ToString()` redacts it — as
  does `RelaySecretsOptions.ToString()`).
  `ConfigFileRelaySigningKeyProvider` is DI-disposed so the cached signing
  key is zeroized at shutdown.
- **Log hygiene:** options instances are never logged where secret-bearing;
  workflows log endpoint/policy/decision outcomes only — no envelope
  payloads, no key material, no connection strings.
- **Framework log clamping (privacy + hot-path):** `Microsoft.AspNetCore`,
  Kestrel, `Grpc`, and `Microsoft.EntityFrameworkCore` categories are clamped
  to `Warning` — default `Information`-level logging would turn stdout into a
  timing + remote-IP + connection-metadata surveillance log *and* create
  stdout lock contention on the hot path. `EnableSensitiveDataLogging()` is
  never called. No code path may log client IPs, raw tokens, mailbox IDs, or
  applicant identities on hot-path traffic. Implemented as a **shared
  extension in `Percolator.Infrastructure`** (e.g.
  `AddPrivacyClampedLogging(ILoggingBuilder)`), applied at **two points**:
  1. the host's `HostApplicationBuilder.Logging` (outer host), and
  2. **inside `KestrelPeerTransportServer.StartAsync`** on its isolated
     inner `WebApplication.CreateBuilder().Logging` — the inner app has its
     own default `ILoggingBuilder`, so outer-host clamping alone would
     still leak remote-IP + HTTP/2 request metadata at `Information`. This
     is a sanctioned `Percolator.Infrastructure` edit (§1.2) and
     automatically protects `Percolator.Relay`, Desktop's embedded
     exchange, and `TestRelayServer` — the privacy floor is defined once
     and holds for every consumer of the transport server.
- **Zero disk residue for RAM-only state:** container runs with **no swap**
  (`memswap_limit = mem_limit`) so swarm entries, rate-limiter maps, and
  in-memory key material are never paged to disk; `ulimit -c 0` (no core
  dumps). Orphaned `.percolator-part` staging files in the blob root are
  swept during startup by the **shared** `IBlobRootInitializer`
  (`Percolator.Application` port — `InitializeAsync(CancellationToken)`
  takes no path argument; `FileSystemBlobRootInitializer` in
  `Percolator.Infrastructure`, next to `LocalFileChunkStore`, receives the
  root directory constructor-injected at composition, matching how
  `LocalFileChunkStore` already gets its root — the sweep is the chunk
  store's own staging-format concern and closes the same residue gap on
  Desktop; `WritableDirectoryPath` stays a pure VO per §2.1).
- **Postgres privacy hygiene (deploy docs):** production Postgres should
  disable `log_statement`/`log_min_duration_statement` parameter logging (so
  routing tokens and identity pins never land in Postgres logs), run on
  encrypted-at-rest storage, and have `autovacuum` tuned so pruned envelopes
  and tokens are physically reclaimed promptly rather than lingering in dead
  tuples.
- **Postgres link:** `SslMode.Disable` is rejected off-loopback
  (`INV-PG-ENCRYPTED-DB-LINK`). Dev compose uses `SslMode.Require` against
  the self-signed postgres service cert; **production against external/
  managed Postgres should use `SslMode.VerifyFull`** (encrypted *and*
  hostname-verified — `Require` alone is MITM-exposed on untrusted
  networks). `VerifyFull` verifies against the system CA bundle; a mounted
  `RootCertificate` file option for self-signed production deployments is a
  prerequisite candidate on `PostgresRelayStorageOptions` (see §3.8 P-2).
- **Listener surface:** exactly two sockets — TCP gRPC (TLS 1.3, HTTP/2) and
  UDP STUN. No HTTP listener, no admin port, no metrics endpoint.
- **`admin` confinement:** runs with Postgres credentials + relay identity
  env only; needs no secret files, binds no sockets, runs no migrations.
- **Migration posture:** `ApplyMigrations` default suits single-instance
  deployments; `SkipMigrations` supports a least-privilege split — a deploy
  step migrates under a DDL-capable role while the runtime role holds
  DML-only grants.
- **Container posture:** non-root UID; read-only root filesystem with the
  blob root and a scratch `tmpfs` as the only writable mounts; drop all
  capabilities + `no-new-privileges`; only the two ports published; base
  image pinned by digest; glibc runtime (vendored `libsignal_shim.so` — no
  musl/Alpine); `nofile: 65536` FD limit (§3.8 H-3).
- **Config integrity:** env binding is fail-closed — a malformed value aborts
  before any socket binds; secret-file existence/readability verified in
  Phase 1 (`RelaySecretsOptions.Validate()` also runs at composition).
- **Graceful teardown:** SIGTERM/SIGINT → `RelayShutdownWorkflow`; secret
  providers are DI-disposed so in-memory key material is zeroized.

### 3.7 Residual / Accepted Risks

- Routing metadata (timing, sizes, token flows) is visible to the host
  operator by design — same exposure class as the desktop's embedded relay.
- In-process notification broker means exactly one replica — recorded as a
  non-goal (§1.2), not a defect.
- Ephemeral TLS cert changes each restart: clients relying on transport-level
  pinning must re-TOFU — by design; stable trust is the protocol-layer
  signing key.

### 3.8 Hot-Path / Cold-Path Split & High-Volume Posture

The hot path is a **first-class architectural partition**, not a follow-up.
Every component on it must be zero-unnecessary-allocation, zero per-request
logging, and bounded in backpressure.

**Hot Path — pure RAM (zero DB, zero disk):**
`ExchangeTransferPipeEndpoint` (RAM-to-RAM streaming),
`ExchangeSwarmTrackerEndpoint`, `UdpStunResponderService`,
`InMemoryMailboxNotificationBroker` live push (`BoundedChannel(256)`).

**Hot Path — DB-backed:** envelope enqueue/drain
(`AuthenticatedRelayEndpoint`, `UnauthenticatedDeliveryEndpoint`,
`AnonymousGroupRelayEndpoint`) and OPK dequeue (`FOR UPDATE SKIP LOCKED`).

**Hot Path — disk-backed:** blind blob streaming via `LocalFileChunkStore` —
must stream chunked writes/reads, never buffer a 100 MB payload in RAM.

**Cold Path (low-frequency control plane):** registration submission + `admin`
moderation, pre-key uploads, profile updates, schema migration, background
pruners, startup/shutdown.

**Pulled into scope (narrow additive changes in `Percolator.Infrastructure*`
— relaxes the §1.2 zero-change non-goal to hot-path/hardening additives
only):**

- **H-1 — Kestrel/HTTP/2 & gRPC bounds on `PeerTransportServerOptions`:**
  `MaxConcurrentConnections`, `Http2.MaxStreamsPerConnection`,
  `Http2.InitialConnectionWindowSize`, `Http2.InitialStreamWindowSize`,
  `Http2.KeepAlivePingDelay`/`KeepAlivePingTimeout`, and explicit gRPC
  max-message-size — required for *both* slowloris/FD-exhaustion resistance
  and high-volume streaming (16 pipes × 10 MiB/s). Additive option fields +
  their application inside `KestrelPeerTransportServer.ConfigureKestrel`;
  env-bound via `ServeEnvBinder` into the relay-local `TransportLimits` VO
  and unpacked onto `PeerTransportServerOptions` at `ServeComposition`
  (§6 T3A). **Dual-profile defaults:** the option
  defaults stay conservative — safe for the Desktop's embedded exchange,
  which shares `KestrelPeerTransportServer` — while `Percolator.Relay`
  overrides them with high-volume server values via `PERCOLATOR_RELAY__LIMITS__*`.
  An L4/L7 edge proxy (Envoy/HAProxy) remains the documented recommended
  production boundary.
- **H-2 — `AddPooledDbContextFactory`** in
  `PostgresServiceCollectionExtensions`: one-line switch eliminating
  per-operation `DbContext` allocation on every enqueue/drain.
- **H-3 — Linux runtime & FD limits:** csproj sets
  `<ServerGarbageCollection>true</ServerGarbageCollection>` and
  `<ConcurrentGarbageCollection>true</ConcurrentGarbageCollection>`;
  `DOTNET_GCHeapHardLimit` ≈ 75–80% of the container memory limit;
  `nofile: 65536` in deploy/compose so high HTTP/2 stream counts never hit
  the 1024-FD default.
- **H-4 — DB pool sizing lever:** `PERCOLATOR_RELAY__POSTGRES__MAXPOOLSIZE`
  tunes the default 20; PgBouncer (transaction pooling) documented for
  larger deployments.
- **H-5 — Pruner isolation:** the three hosted pruners delete in bounded
  batches on staggered intervals (existing batched-delete convention) so
  sweeps never lock hot tables or spike Postgres WAL mid-traffic — verified
  at review, not re-implemented.
- **H-6 — `RelayOpsSummaryLogger` (in scope, aggregate-only):** periodic
  structured log with **coarse aggregate counters only** — active pipes,
  active swarms, queue totals, pool wait, rate-limit drops. The logger
  consumes a shared **`IRelayOpsSnapshot` port**
  (`Percolator.Application/Hosting/`, implemented by a
  `Percolator.Infrastructure` provider over the `InMemory*` components) —
  read-only, **in-memory atomic counters only** — zero `SELECT COUNT(*)`
  queries against hot tables, zero reaching into concrete `InMemory*` types
  from the host. The port's contract permits **zero per-identity,
  per-mailbox, per-swarm, or per-IP fields** — the privacy invariant is
  enforced at the type level. The only observability v1 gets; honors the
  no-metrics-endpoint non-goal; gives Desktop a ready-made status snapshot
  later.

**Still prerequisites (tracked, not in this slice):**

- **P-2 — `PostgresRelayStorageOptions.RootCertificate` file option** for
  `SslMode.VerifyFull` against self-signed/managed-CA Postgres (`VerifyFull`
  already works against public-CA managed Postgres with no change).
- **P-3 — Pending-registration bound:** `PendingApproval` rows have no cap
  or TTL (§3.4) — needs a `MaxPendingRegistrations` policy check or a
  pending-row TTL prune on `IPendingMailboxRegistrationRepository`.

---

## 4. High-Value Unit Testing Matrix

Three-tier split (matching repo conventions: NUnit 4 + FluentAssertions;
`Testcontainers.PostgreSql` for the Postgres integration slice). Fakes are
hand-written recording doubles that capture **sequences and domain
outcomes**, never mock-verify counts. Assertions target `DomainError.Code`
values and `DomainResult` variants — never `Description` strings,
serialized formats, or private internals. `[TestCase]` parameterization
consolidates input matrices (unit-testing.md Rule A).

### 4.1 `Percolator.Application.Tests` — shared engine (fast unit)

| Test Category | Target Feature / State | Verifies (Observable Behavior) | Low-Brittle Guarantee |
| :--- | :--- | :--- | :--- |
| Startup ordering | `RelayStartupWorkflow` | Steps run strictly in the composed list order (migrate → hosted services → identity → STUN → transport) | Fake ports record invocation order; sequence asserted |
| Startup rollback | Failure at step index N | Previously started handles stop in reverse; `STARTUP_FAILED`-class `DomainResult` returned; transport failure after STUN bound → STUN stopped | Recorded stop-sequence on fakes |
| Admission gate | `SkipMigrations` policy | Composition omits `ApplyMigrationsStep` under `SkipMigrations` → `IRelayDatabaseMigrator` fake never invoked; `ApplyMigrationsStep` itself calls `MigrateAsync` exactly once | Asserts uninvoked fake + single-call step (observable absence/count) |
| Fail-closed identity | `ResolveRelayIdentityStep` / `VerifyRelayIdentity` | `Pinned` id ≠ provider-derived → `Failure` and `IPeerTransportServer` never started; `Unpinned` passes; step also eagerly loads `ServerSecretParams` (corrupt params → startup failure) | Asserts transport fake unstarted |
| Identity pin | `RelayIdentityPin` | `Unpinned` passes with any derived id; `Pinned` match passes; `Pinned` mismatch fails closed | `DomainResult` assertions via `[TestCase]` |
| Fault tolerance | `RelayShutdownWorkflow` | Reverse-order stop; a throwing handle doesn't abort remaining teardown | Recorded order + all handles stopped |
| Step behavior | `StartStunResponderStep`/`StartTransportStep` | STUN starts via `IStunResponderPort`; transport binds `StartAsync(bindAddress, preferredPort)` verbatim — including `preferredPort: null`/ephemeral for harness/Desktop; `port != 0` is enforced at the relay's `ServeBindEndpoint`, not the step | Fake port assertions |
| Ops snapshot contract | `IRelayOpsSnapshot` | Snapshot carries only the whitelisted aggregate counters — no per-identity/IP/swarm fields exist on the contract | Type/field whitelist assertion |

### 4.2 `Percolator.ApplicationIntegrationTests` — real providers

| Test Category | Target Feature / State | Verifies (Observable Behavior) | Low-Brittle Guarantee |
| :--- | :--- | :--- | :--- |
| Real boot path | `TestRelayServer` via `RelayStartupWorkflow` | The harness boots through the **real** workflow on both SQLite and Testcontainers Postgres — every existing `Scenarios/` test then exercises the production boot path | Refactor of `TestRelayServer` to call the shared workflow; existing scenario suite unchanged |
| Fail-closed identity | Pin mismatch during real startup | Composed identity ≠ live key material → startup fails and the transport socket never binds | Real startup failure + port-unbound assertion |
| Moderation round-trip | `IExchangeRegistrationModerationService` vs real repos | Stage `PendingApproval` → `GetPendingRegistrationsAsync` surfaces it → `Approve`/`Reject`/`Block` → status latched — on both persistence providers | Real DB traversal, public API only |
| Blob hygiene | `.percolator-part` sweep vs real `LocalFileChunkStore` | Orphaned staging files deleted; legitimate `.blob` files untouched | Real filesystem + real chunk store |
| Hot-path pooling | H-2 `AddPooledDbContextFactory` | Pooled `IDbContextFactory<PercolatorRelayDbContext>` resolves and sustains concurrent checkouts | Concurrent-checkout behavior on Testcontainers Postgres |

### 4.3 `Percolator.Relay.Tests` — host-specific (NUnit + `InternalsVisibleTo`)

| Test Category | Target Feature / State | Verifies (Observable Behavior) | Low-Brittle Guarantee |
| :--- | :--- | :--- | :--- |
| Admission gate | `CliVerbParser` argv matrix | `[]`/`serve` → `ServeCliVerb`; `admin registrations list` → `ListRegistrationsCliVerb`; `…approve\|reject\|block <id>` → `DecideRegistrationCliVerb`; bare `admin`, unknown verb, missing/extra args → `Failure(USAGE_ERROR)` | Asserts result variant + error code, not parser internals |
| Admission gate | `PostgresEnvBinder` required fields | Missing `DATABASE`/`USERNAME`/`PASSWORDFILE` → `CONFIG_MISSING`; out-of-range `PORT`/`MAXPOOLSIZE`/`COMMANDTIMEOUT`/`CONNECTTIMEOUT` → `CONFIG_INVALID`; `SSLMODE=Disable` + non-loopback → `CONFIG_INVALID` | Dictionary-backed `IEnvVarSource`; asserts `DomainError.Code` |
| Credential channel | `PASSWORDFILE` loading | File contents land in `PostgresRelayStorageOptions.Password`; an inline `PASSWORD` env var is rejected/absent | Asserts bound option value only |
| Credential edge | `PASSWORDFILE` Linux mounts | Trailing `\n`/`\r\n` trimmed; empty/whitespace-only file → `SECRET_FILE_UNREADABLE`/`CONFIG_INVALID` | `[TestCase]` fixture files |
| Secret boundary | `SecretFileReader` permission gate | `0400` file loads; group/world-readable (`mode & 0o077 != 0`) → `SECRET_FILE_UNREADABLE`; missing file → same | Temp-file fixture + result code; no buffer internals |
| Admission gate | `ServeEnvBinder`/`AdminEnvBinder` | Serve-only vars absent for `admin` (no secrets/STUN/blob required); malformed `RELAYIDENTITYID` → `CONFIG_INVALID`; `admin` never requires signing-key paths | Separate binder outputs assert isolation of the two verbs |
| Identity binding | Phase-1 identity pin env | `RELAYIDENTITYID` set → `RelayIdentityPin.Pinned`; unset → `Unpinned`; malformed → `Failure` | Asserts bound pin value |
| Hosted-services step | `StartHostedServicesStep` (relay-local) | `host.StartAsync()` invoked via `IHostLifetimePort`; handle pushed onto `StartedComponents` | Fake lifetime port records calls |
| Moderation dispatch | `ModerationDispatch` (CLI adapter) | `ListRegistrationsCliVerb` → `GetPendingRegistrationsAsync`; `Decide` → matching `Approve\|Reject\|BlockAsync`; service `DomainResult` returned verbatim | Recording fake service; no wrap logic |
| Exit mapping | `ExitCodeMapper` | Each `RelayHostErrorCodes` member → its `HostExitCode`; unknown code → `StartupFailed`; `DomainResult.Success` → 0 | Closed-table assertions over the enum |
| VO parsing | `ServeBindEndpoint`/`MountedFilePath` | Port 0 rejected; unrooted/empty rejected; valid input parses | `DomainResult` assertions via `[TestCase]` matrix |
| Ops logger | `RelayOpsSummaryLogger` | Output carries only the whitelisted aggregate keys, values from the injected `IRelayOpsSnapshot`; zero DB-port in ctor | Key-whitelist/absence + ctor-signature audit |
| Privacy guard | Framework log clamping | `ILoggerFactory.CreateLogger(category).IsEnabled(LogLevel.Information)` is `false` for `Microsoft.AspNetCore`, Kestrel, `Grpc`, `Microsoft.EntityFrameworkCore` on the built serve host **and** a serve-boot stdout capture shows zero `Information`-level lines from those categories (covers the inner `WebApplication` clamp inside `KestrelPeerTransportServer.StartAsync`) | Asserts observable logger state + stdout — a future host-builder change cannot silently re-enable request/IP logging |
| Hot-path bounds | `ServeEnvBinder` H-1 fields | Valid `MaxConcurrentConnections`/`MaxStreamsPerConnection`/window/keepalive/message-size values bind; zero/negative/malformed → `CONFIG_INVALID` | `[TestCase]` matrix over `DomainError.Code` |
| Composition | `ServeComposition`/`AdminComposition` | Serve provider resolves all lifecycle steps + adapters; admin provider resolves only DB slice + moderation service — never STUN/transport/secrets/hosted pruners | Service-resolution assertions on built provider |
| CLI smoke | `serve`/`admin` process contract | `admin` with valid env exits 0 and prints registrations; `serve` with missing secrets exits `SecretLoadError` without binding sockets | Exit-code + stdout assertions on the built binary (thin e2e) |

---

---

## 5. Cross-Layer Infrastructure Alignment

### 5.1 Port ↔ Adapter Alignment Audit

Every port consumed by the host's composition roots resolves to exactly one
concrete adapter — all already implemented and DI-registered by
`AddPercolatorRelayServer` / `AddPercolatorRelayPostgresPersistence`, except the
host-local lifecycle adapters introduced by this plan (§2).

| Port / service | Adapter | Registered by |
| :--- | :--- | :--- |
| `IRelayDatabaseMigrator` | `PostgresRelayDatabaseMigrator` | `AddPercolatorRelayPostgresPersistence` |
| `IRelayAciIdentityKeyPinRepository` | `PostgresRelayAciIdentityKeyPinRepository` | `AddPercolatorRelayPostgresPersistence` |
| `ILocalRelayAssociationRepository` | `PostgresLocalRelayAssociationRepository` | `AddPercolatorRelayPostgresPersistence` |
| `IPendingMailboxRegistrationRepository` | `PostgresPendingMailboxRegistrationRepository` | `AddPercolatorRelayPostgresPersistence` |
| `IRelayPreKeyRepository` | `PostgresRelayPreKeyRepository` | `AddPercolatorRelayPostgresPersistence` |
| `IRelayProfileRepository` | `PostgresRelayProfileRepository` | `AddPercolatorRelayPostgresPersistence` |
| `IRelayLedgerRepository` | `PostgresRelayLedgerRepository` | `AddPercolatorRelayPostgresPersistence` |
| `IRelayMailboxCapabilityStore` | `PostgresRelayMailboxCapabilityStore` | `AddPercolatorRelayPostgresPersistence` |
| `IDbContextFactory<PercolatorRelayDbContext>` | EF pooled factory (H-2) | `AddPercolatorRelayPostgresPersistence` |
| Hosted: `RelayPreKeyDirectoryPruner`, `RelayProfileSlotPruner`, `RelayQueuedEnvelopePruner` | — | `AddPercolatorRelayPostgresPersistence` (serve only; `admin` builds a raw `ServiceProvider` that never starts `IHostedService`s, so it safely reuses this extension) |
| `IRelaySigningKeyProvider`, `IRelayServerSecretParamsProvider` | `ConfigFileRelaySigningKeyProvider`, `ConfigFileRelayServerSecretParamsProvider` | `AddConfigFileRelaySecrets` |
| `PublicIdentityId` (relay identity) | — | `AddPercolatorRelayServer` |
| `RelayEphemeralTokenStore`, `NativeSealedSenderAdapter`, `InMemorySwarmTrackerRegistry`, `InMemoryTransferPipeBroker` | — | `AddPercolatorRelayServer` |
| `IMailboxNotificationBroker` | `InMemoryMailboxNotificationBroker` | `AddPercolatorRelayServer` |
| `ZkgroupCryptographyService`; facades `IZkGroupVerifier`, `IZkProofEngine`, `IZkGroupCryptoOperations` | `ZkgroupCryptographyService` | `AddPercolatorRelayServer` |
| `IGroupWireCodec` | `ProtobufGroupWireCodec` | `AddPercolatorRelayServer` |
| Scoped: `AuthenticatedRelayEndpoint`, `UnauthenticatedDeliveryEndpoint`, `AnonymousGroupRelayEndpoint`, `ExchangeSwarmTrackerEndpoint`, `ExchangeTransferPipeEndpoint` | — | `AddPercolatorRelayServer` |
| `ITransportCertificateProvider` | `InMemoryTransportCertificateProvider` (ephemeral — spec-mandated) | `ServeComposition` |
| `IPeerTransportServer` | `KestrelPeerTransportServer` + `PeerTransportServerOptions` (H-1 bounds); **no `IHostedService` facade** — host drives `StartAsync(bind, port)` explicitly | `ServeComposition` |
| `IUdpStunEndpointProvider` | `UdpStunResponderService` + `UdpStunResponderOptions`; driven via `IStunResponderPort`, no `IHostedService` facade | `ServeComposition` |
| `IAuthenticatedMemberRateLimiter` | `InMemoryAuthenticatedMemberRateLimiter` + `AuthenticatedMemberRateLimiterOptions` | `ServeComposition` |
| `IRelayHostingPolicyProvider` | `RelayHostingPolicyHolder` (env-bound `RelayHostingPolicy`) | `ServeComposition` |
| `IExchangeRegistrationModerationService` | `ExchangeRegistrationModerationService` (scoped) | `ServeComposition` |
| `ILocalChunkStore` | `LocalFileChunkStore` (env-bound blob root) | `ServeComposition` |
| `IEventBus`/`IEventPublisher`/`IEventSubscriber` | `InMemoryEventBus` | `ServeComposition` |
| `IDateTimeProvider`, `TimeProvider` | `SystemDateTimeProvider`, `TimeProvider.System` | `ServeComposition` |
| `ICryptoEngine` | `SignalCryptoEngine` + `CryptographyOptions` | `ServeComposition` |
| `RelayAciProofOfPossessionService` (scoped) | — | `ServeComposition` |
| `RelayBlobRetentionPruner` (`IHostedService`) | — | `ServeComposition` — constructed with env-bound blob root/quota/TTL (`BLOBS__*`); the `AddBlobStorageInfrastructure` bundle is **not** used (it pulls client ports `IRelayBlobClient`/`IChannelRelayResolver`) |

`ServeComposition` deliberately registers the serve-side subset directly
(mirroring `TestRelayServer`) instead of calling `AddTransportInfrastructure` /
`AddBlobStorageInfrastructure` — those client-side bundles pull ingress,
handshake, drain, outbox, and client gRPC machinery the host must not run.

| New port/type (shared or host-local) | Implementation | Registered by |
| :--- | :--- | :--- |
| `IRelayLifecycleStep`, `ILifecycleHandle`, `RelayLifecycleContext`, `RelayStartupWorkflow`, `RelayShutdownWorkflow` (shared — `Percolator.Application/Hosting/`) | — | `ServeComposition` (ordered step list) |
| `ApplyMigrationsStep`, `ResolveRelayIdentityStep`, `StartStunResponderStep`, `StartTransportStep` (shared) | — | `ServeComposition` |
| `StartHostedServicesStep` (relay-local) | — | `ServeComposition` |
| `IStunResponderPort` (shared — `Percolator.Application/Hosting/`) | `StunResponderAdapter` (shared — `Percolator.Infrastructure`, over `UdpStunResponderService`) | `ServeComposition` |
| `RelayIdentityPin` + `VerifyRelayIdentity` (shared — `Percolator.Application/Hosting/`) | — | — |
| `IBlobRootInitializer` (shared — `Percolator.Application`) — `Task<DomainResult> InitializeAsync(CancellationToken)`, **no path argument** | `FileSystemBlobRootInitializer` (shared — `Percolator.Infrastructure`, next to `LocalFileChunkStore`); the root directory is **constructor-injected at composition** — same pattern `LocalFileChunkStore` already uses — so the shared port never sees host-local path VOs | `ServeComposition` |
| `IRelayOpsSnapshot` (shared — `Percolator.Application/Hosting/`, strictly aggregate-only) | `RelayOpsSnapshotProvider` (shared — `Percolator.Infrastructure`, over the `InMemory*` components) | `ServeComposition` |
| `IHostLifetimePort` (relay-local) | `GenericHostLifetimeAdapter` (`Adapters/Hosting/`) | `ServeComposition` |
| `IEnvVarSource` (relay-local) | `SystemEnvVarSource` | Both compositions |
| `SecretFileReader` (concrete — §2.5) | `SecretFileReader` | Both compositions |
| Shared privacy log-clamping (§3.6) | `AddPrivacyClampedLogging` extension (`Percolator.Infrastructure`) — applied on the outer host **and** inside `KestrelPeerTransportServer.StartAsync`'s inner `WebApplication` | `Program`/`ServeComposition` + `KestrelPeerTransportServer` |

Zero ports remain unimplemented; zero adapters are invented for ports that
already have one. No in-memory stand-in substitutes a Postgres adapter in
production paths. `TestRelayServer` is refactored to boot through the shared
workflow (§4.2) so the integration suite verifies the production boot path —
a test-harness change, no production behavior delta.

### 5.2 Schema & Wire Parity

- **Zero schema changes**: the host uses the existing squashed
  `InitialRelaySchema` EF migrations (13 tables) verbatim. No new tables,
  columns, or indexes. `admin` reads/writes `PendingMailboxRegistration` only —
  the schema the endpoints already own.
- **Zero wire changes**: no new proto files, service definitions, or message
  fields. The five gRPC services and the STUN codec are untouched.
- **Zero API-behavior changes**: endpoint logic, policies, engines, and repos
  are composed unmodified. The only shared-code deltas are the two additive
  hardening items (H-1 options fields on `PeerTransportServerOptions` consumed
  by `KestrelPeerTransportServer`; H-2 `AddPooledDbContextFactory` swap in
  `PostgresServiceCollectionExtensions`) — both backward-compatible,
  default-preserving.

### 5.3 Legacy Artifact Excise

Nothing to excise: the project references Domain/Application/Infrastructure/
Infrastructure.Postgres/PluginSdk only. `PercolatorDbContext` (SQLite/desktop),
`VaultService`, Windows-only paths, and desktop persona stores are never
referenced. `.percolator-part` sweep lives in the host's blob-root initializer
(the desktop sweep remains untouched).

### 5.4 Deployment Artifacts

| Artifact | Purpose |
| :--- | :--- |
| `Percolator.Relay/Dockerfile` | Multi-stage: `mcr.microsoft.com/dotnet/sdk:10.0@sha256:<digest>` build → `mcr.microsoft.com/dotnet/runtime-deps:10.0@sha256:<digest>` (self-contained, glibc for `libsignal_shim.so`); base images pinned by digest per §3.6; non-root `app` user; `ulimit -c 0`-compatible; `ENTRYPOINT ["percolator-relay"]` |
| `Percolator.Relay/.dockerignore` | Excludes `bin/`/`obj/`/tests/docs from build context |
| `Percolator.Relay/docker-compose.yml` | Dev stack: `postgres:17` (TLS self-signed cert provisioned via init script) + `relay` service; secrets via `secrets:` mounts; `PERCOLATOR_RELAY__*` env; `nofile: 65536`; `memswap_limit`; port `PERCOLATOR_RELAY__TRANSPORT__PORT` + STUN UDP published; `127.0.0.1:5432` optional publish for host-run dev |

Complete env surface (serve): `PERCOLATOR_RELAY__POSTGRES__{HOST,PORT,DATABASE,USERNAME,PASSWORDFILE,SSLMODE,MAXPOOLSIZE,COMMANDTIMEOUT,CONNECTTIMEOUT}`,
`PERCOLATOR_RELAY__TRANSPORT__{PORT,BINDADDRESS}`,
`PERCOLATOR_RELAY__STUN__PORT`,
`PERCOLATOR_RELAY__SECRETS__{SIGNINGPUBLICKEYFILE,SIGNINGPRIVATEKEYFILE,SERVERSECRETPARAMSFILE}`,
`PERCOLATOR_RELAY__{RELAYIDENTITYID,BLOBROOT,MIGRATIONPOLICY,REGISTRATIONSTRATEGY}`,
`PERCOLATOR_RELAY__LIMITS__{MAXCONCURRENTCONNECTIONS,MAXSTREAMSPERCONNECTION,INITIALCONNECTIONWINDOWSIZE,INITIALSTREAMWINDOWSIZE,KEEPALIVEPINGDELAY,KEEPALIVEPINGTIMEOUT,MAXRECEIVEMESSAGESIZE}`,
`PERCOLATOR_RELAY__POLICY__{MAXMAILBOXES,MAXMAILBOXBYTES,ENVELOPETTL}` + `PERCOLATOR_RELAY__RATELIMIT__*` (`AuthenticatedMemberRateLimiterOptions` fields),
`PERCOLATOR_RELAY__BLOBS__{MAXQUOTABYTES,TTL}` (feeds `RelayBlobRetentionPruner`),
`PERCOLATOR_RELAY__FEATURES` (default `All`; STUN is a feature flag — no separate enable toggle),
`DOTNET_GCHeapHardLimit` (container). Admin verb subset:
`PERCOLATOR_RELAY__POSTGRES__*` + `PERCOLATOR_RELAY__RELAYIDENTITYID` only.

Not env-exposed: `AUTOAPPROVELOCALHOST` is pinned `false` in code (§3.4
footgun — never an env toggle on a standalone host); `POSTGRES__ROOTCERTFILE`
is deferred with P-2; `PASSWORD` inline env is rejected.

### 5.5 QMS Impact Analysis

- New deployable software item `DEP-RELAY-HOST`: a `Percolator.Relay/Design.md`
  is created documenting the host as the composition root for the existing
  DEP-level relay allocations (`DEP-RELAY-SERVER-*`, `DEP-STUN-*`,
  `DEP-POSTGRES-PERSISTENCE-*`).
- New shared `Percolator.Application/Hosting/` types (lifecycle engine,
  `RelayIdentityPin`/`VerifyRelayIdentity`, `IRelayOpsSnapshot`) and shared
  `Percolator.Infrastructure` adapters (`StunResponderAdapter`,
  `FileSystemBlobRootInitializer`, `RelayOpsSnapshotProvider`,
  `AddPrivacyClampedLogging`) extend the existing DEP-level hosting/infra
  allocations — additive, no new cross-item behavior contracts.
- No requirement changes to SRS/SDS items; H-1/H-2 are additive infrastructure
  hardening within existing DEP allocations.
- `TestRelayServer` boots via the shared workflow — test-harness alignment,
  not a behavior change.
- The QMS implementation-review cycle runs after code lands, per skill.

### 5.6 Verification Commands

```
dotnet build source/Percolator.Relay/Percolator.Relay.csproj
dotnet test source/Percolator.Relay.Tests
docker build -f source/Percolator.Relay/Dockerfile -t percolator-relay:dev source/
docker compose -f source/Percolator.Relay/docker-compose.yml up --build
# smoke: grpcurl-style TLS 1.3 handshake probe + STUN binding request
```

---

## 6. Parallel Implementation Plan (Waves & Tickets)

Inside-out + Step-0 approach: **Wave 0 + Wave 1 freeze `.sln`/`.csproj`
files and shared contracts first**, which eliminates ~90% of merge
conflicts and unlocks 4–5 fully independent parallel lanes in Wave 2.

### Wave 0 — Skeleton & Solution Wiring *(Sequential — 1 ticket)*

- **T0:** Finalize `Percolator.Relay.csproj`
  (`ServerGarbageCollection`, `ConcurrentGarbageCollection`, H-3;
  `InternalsVisibleTo` → `Percolator.Relay.Tests`) + create
  `Percolator.Relay.Tests.csproj` and wire both into `Percolator.sln`.
- *Why first:* once `.sln`/`.csproj` references are committed, no parallel
  agent needs to touch them (SDK-style projects auto-include new `*.cs`
  files).

### Wave 1 — Inside Layer: Shared Contracts & Pure VOs *(2 parallel tickets, zero overlap)*

- **T1A (`Percolator.Application/Hosting/` + `Percolator.Application.Tests`):**
  shared lifecycle engine (`IRelayLifecycleStep`, `ILifecycleHandle`,
  `RelayLifecycleContext`, `RelayStartupWorkflow`, `RelayShutdownWorkflow`),
  shared ports (`IStunResponderPort`, `IBlobRootInitializer`,
  `IRelayOpsSnapshot`), `RelayIdentityPin`/`VerifyRelayIdentity`, and shared
  steps (`ApplyMigrationsStep`, `ResolveRelayIdentityStep`,
  `StartStunResponderStep`, `StartTransportStep`). Unit tests per §4.1.
- **T1B (`Percolator.Relay/Domain/` + `Percolator.Relay.Tests`):**
  host-local pure VOs & enums (`CliVerb`, `ModerationDecision`,
  `MountedFilePath`, `WritableDirectoryPath`, `ServeBindEndpoint`,
  `StartupMigrationPolicy`, `TransportLimits`, `RelayHostErrorCodes`) +
  `[TestCase]` matrices. **`TransportLimits`** is the relay-local VO that
  carries the H-1 Kestrel/HTTP-2/gRPC bounds — `ServeEnvBinder` (T2C)
  writes into it, `ServeComposition` (T3A) unpacks it onto
  `PeerTransportServerOptions`. This keeps T2C independent of T2A's
  options-property additions (no Wave-2 compile dependency).

### Wave 2 — Middle Layer: Infrastructure, Host Adapters & Deploy *(up to 5 parallel tickets)*

Once Wave 1 merges, these touch completely disjoint folders:

- **T2A (`Percolator.Infrastructure/Transport/` + logging ext) — file-level
  ownership:** H-1 dual-profile Kestrel/HTTP/2/gRPC bounds on
  `PeerTransportServerOptions` + `KestrelPeerTransportServer`;
  `AddPrivacyClampedLogging` — applied on the outer host **and** inside
  `KestrelPeerTransportServer.StartAsync`'s inner `WebApplication`;
  `StunResponderAdapter` (`IStunResponderPort`).
  *Files owned:* `Transport/PeerTransportServerOptions.cs`,
  `Transport/KestrelPeerTransportServer.cs`, `Transport/StunResponderAdapter.cs`
  (new), the logging extension file. **Do not touch** the four
  `Transport/InMemory*.cs` files (T2B's surface).
- **T2B (`Percolator.Infrastructure` storage/ops files + `.Postgres/`) —
  file-level ownership:** `FileSystemBlobRootInitializer`
  (`.percolator-part` sweep next to `LocalFileChunkStore`);
  `RelayOpsSnapshotProvider` (`IRelayOpsSnapshot`, atomic in-memory
  counters only); H-2 `AddDbContextFactory` → `AddPooledDbContextFactory`
  in `PostgresServiceCollectionExtensions`.
  *Files owned:* `FileSystemBlobRootInitializer.cs`,
  `RelayOpsSnapshotProvider.cs` (new, next to the `InMemory*` components),
  `Transport/InMemoryTransferPipeBroker.cs`,
  `Transport/InMemorySwarmTrackerRegistry.cs`,
  `Transport/InMemoryMailboxNotificationBroker.cs`,
  `Transport/InMemoryAuthenticatedMemberRateLimiter.cs`,
  `Percolator.Infrastructure.Postgres/DependencyInjection/PostgresServiceCollectionExtensions.cs`.
  Counter status (verified): `InMemoryTransferPipeBroker` already exposes
  `ActivePipeCount`/`PendingPipeCount`; `InMemorySwarmTrackerRegistry`
  already exposes `ActiveSwarmCount`/`GetActivePeerCount`;
  `InMemoryMailboxNotificationBroker` and
  `InMemoryAuthenticatedMemberRateLimiter` need additive read-only
  `Interlocked` counters (subscriber/drop and rate-limited counts).
  **Do not touch** `KestrelPeerTransportServer.cs` /
  `PeerTransportServerOptions.cs` (T2A's surface). Same `Transport/`
  folder — merge stays clean because the file sets are disjoint.
- **T2C (`Percolator.Relay/Adapters/Environment/` + tests):**
  `IEnvVarSource`/`SystemEnvVarSource`, `SecretFileReader` (Linux
  `0400`/`mode & 0o077` gate + newline trimming + buffer zeroization),
  `PostgresEnvBinder`, `ServeEnvBinder` (H-1 limits bound into the
  relay-local `TransportLimits` VO — **never** `PeerTransportServerOptions`
  properties, so T2C has zero T2A dependency), `AdminEnvBinder`
  + unit test matrix.
- **T2D (`Percolator.Relay/Adapters/Cli/` + `Adapters/Hosting/` +
  `Application/Serve/` + tests):** `CliVerbParser`, `ModerationDispatch`,
  `ConsoleModerationRenderer`, `HostExitCode`, `ExitCodeMapper`;
  `IHostLifetimePort`, `GenericHostLifetimeAdapter`,
  `StartHostedServicesStep`, `RelayOpsSummaryLogger` (consumes
  `IRelayOpsSnapshot` from T1A) + unit tests.
- **T2E (`Percolator.Relay/Deploy/`):** digest-pinned `Dockerfile`,
  `.dockerignore`, dev `docker-compose.yml` (TLS Postgres init script,
  `nofile: 65536`, `memswap_limit`, secrets mounts), deploy docs.
  *(Depends only on the frozen env-var contract in §5.4 — zero C# overlap.)*

### Wave 3 — Outer Layer: Composition & Integration Convergence *(2 parallel tickets)*

- **T3A (`Percolator.Relay/Composition/` + `Program.cs` +
  `Percolator.Relay.Tests`):** `ServeComposition` (incl. unpacking the
  relay-local `TransportLimits` VO onto `PeerTransportServerOptions` — the
  single point where T2C's bound values meet T2A's properties),
  `AdminComposition`, thin `Program.cs`, framework log-clamping test,
  composition isolation tests, thin `serve`/`admin` CLI smoke tests.
- **T3B (`Percolator.ApplicationIntegrationTests`):** refactor
  `TestRelayServer` to boot through `RelayStartupWorkflow` /
  `RelayShutdownWorkflow`; add integration tests across the SQLite +
  Postgres matrix — fail-closed identity-pin mismatch,
  `IExchangeRegistrationModerationService` round-trip, `.percolator-part`
  orphan sweep, H-2 pooled `DbContext` concurrent checkout (§4.2).

### Wave 4 — End-to-End Container Smoke & QMS *(Sequential — 1 ticket)*

- **T4:** `docker build` + `docker compose up --build`, TLS 1.3 gRPC +
  STUN smoke probes, `Percolator.Relay/Design.md` (`DEP-RELAY-HOST`), and
  the QMS implementation-review cycle.

### 6.1 Rules for Parallel Agents

1. Every ticket carries an explicit **"Files Owned / Do Not Touch"** block —
   especially T2A vs T2B so neither touches the other's folders in
   `Percolator.Infrastructure`.
2. Each ticket must be **green on `dotnet test` in isolation** before its
   branch/worktree merges back.
3. **No shared DI/composition in Wave 2** — `ServeComposition`/
   `AdminComposition` wiring waits for Wave 3 so parallel agents never
   fight over the same files.

### 6.2 Git-Worktree Execution Pattern (Waves 1–3)

The repo already uses worktrees; separate directories eliminate
`bin/`/`obj/` file-lock collisions when parallel agents run
`dotnet build`/`dotnet test` simultaneously.

1. Merge the previous wave into `feature/relay` and run `dotnet restore`
   once (warms `~/.nuget/packages`).
2. Cut one worktree per ticket off `feature/relay`, e.g.
   `git -C percolator.git worktree add ../relay-t2a relay/t2a` (branch
   created off `feature/relay`).
3. Each worktree must pass `dotnet test` on its target test project before
   merging back into `feature/relay`.
4. Remove finished worktrees (`git worktree remove`) before cutting the
   next wave.
5. Wave-3 Testcontainers safety: T3A and T3B can run Testcontainers in
   parallel across worktrees — Testcontainers binds random ephemeral host
   ports automatically.
