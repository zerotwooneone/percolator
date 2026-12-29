# ApplicationIntegrationTests — Provider-Parity Hardening Plan

Branch: `feature/app-integration-tests` (off `main` @ `96bfd9f1`, post-`feature/relay` merge).

## 0. Current State

The relay wave left this project in good shape: `TestRelayServer` boots and tears
down through the real `RelayStartupWorkflow`/`RelayShutdownWorkflow`, and
`PostgresIntegrationFixture` (a `[SetUpFixture]` over
`PERCOLATOR_TEST_POSTGRES_CS` else Testcontainers `postgres:17-alpine`) gives the
assembly one shared Postgres with per-test `TRUNCATE` isolation.

**Gaps this plan closes:**

- No full-system `Scenarios/*` runs against Postgres — Sqlite only. The gRPC →
  endpoint → Postgres → drain → swarm/pipe hot path has never been exercised
  end-to-end on the production provider.
- `TestRelayServer` has drifted from `ServeComposition`: in-memory secrets on the
  Postgres leg, no `IRelayOpsSnapshot`, interface-only rate-limiter/broker
  registrations (invisible to `RelayOpsSnapshotProvider`), and a hardcoded
  `new PeerTransportServerOptions()`.
- `TestNetworkTopology.CreateRelayAsync` cannot pass
  `PostgresRelayStorageOptions` — scenario parameterization needs harness
  plumbing first.
- P-3 (`MaxPendingRegistrations` + `PendingRegistrationTtl`, landed on `main`)
  has endpoint + repo-contract coverage but no wire-driven lifecycle test.
- `Percolator.Relay`'s verbs (`init`/`identity`/`migrate`/`serve`/`healthcheck`/
  `admin`) have never been booted end-to-end against real Postgres.

**Postgres schema landmine (verified):** `relay_mailbox_capabilities` (PK
`RoutingToken`), `relay_prekeys`/`relay_pq_onetime_prekeys` (PK
`(RoutingToken, DeviceId)`), and `relay_aci_identity_key_pins` (PK `Aci`) are
**not partitioned by `RelayId`** — one Postgres database models exactly one
relay. Two relays on the shared fixture DB silently overwrite each other's
capabilities/tokens/envelopes. All multi-relay Postgres designs below respect
this: **max one Postgres relay per database, ever.**

## 1. Work Slices

### S1 — Rewire `TestRelayServerPostgresSwitchTests` to the shared fixture ✅ done

**Acceptance:**
- [x] No `Assert.Ignore` / env-var read in the test body; uses `RequirePostgres()`
  and `ResetAsync()`.
- [x] Test executes (not skipped) when Docker is available; still skips correctly
  when it is not.

### S2 — Re-home misplaced infrastructure tests ✅ done

- `PooledRelayDbContextFactoryIntegrationTests` → `Postgres.Tests/Concurrency`
  (rewritten against `PostgresFixture` + direct `AddPercolatorRelayPostgresPersistence`
  composition — no `TestRelayServer` dependency).
- `BlobRootInitializerIntegrationTests` → merged into the existing
  `FileSystemBlobRootInitializerTests` in `Percolator.Infrastructure.Tests` (only
  the real-`LocalFileChunkStore` round-trip case was unique).

### S3h — Harness alignment slice *(prerequisite for S3–S5)*

Close the `TestRelayServer`/`TestNetworkTopology` drift so scenario
parameterization and traffic assertions become possible:

1. **`TestNetworkTopology`**: `CreateRelayAsync` gains an optional
   `PostgresRelayStorageOptions?` (or topology-level default) forwarded to
   `TestRelayServer.StartAsync`.
2. **`TestRelayServer` Postgres leg aligned with `ServeComposition`**: replace
   `InMemoryRelayIdentityKeyStore` + `InMemoryRelayServerSecretParamsProvider`
   with real file-bound secrets via `RelaySecretGenerator`/`AddConfigFileRelaySecrets`,
   and omit `ILocalIdentityKeyStore` on Postgres
   (`INV-PG-OPERATIONAL-SCHEMA-ONLY` — a Postgres relay has zero local identity
   store). Every Postgres scenario then exercises the real root-secret boundary.
   (Sqlite leg may keep in-memory secrets — Desktop embedded parity.)
3. **`IRelayOpsSnapshot` wiring**: register the concrete
   `InMemoryAuthenticatedMemberRateLimiter` + `InMemoryMailboxNotificationBroker`
   singletons first, forward the interfaces to them (as `ServeComposition` does),
   then register `RelayOpsSnapshotProvider` so `Capture()` observes the live
   endpoint instances.
4. **`PeerTransportServerOptions` passthrough**: `StartAsync`/`ComposeAsync`
   accept optional options so H-1 limit tests can clamp
   `MaxReceiveMessageSize`/`MaxConcurrentConnections`.

**Acceptance:**
- [ ] All four gaps closed; existing scenarios unchanged and green on Sqlite.
- [ ] Postgres boot composes without `ILocalIdentityKeyStore` and loads secrets
      from the real file boundary.

### S3 — Provider-parameterized full-system scenarios

Parameterize **both** `FullSystemGroupAndSwarmLifecycleIntegrationTests` and
`MultiDeviceAndAccountLifecycleIntegrationTests` over `{Sqlite, Postgres}`.
`MultiDevice...` is fast and exercises Postgres surface `FullSystem` never
touches: secondary-device provisioning/linking/listing/unlinking, multi-device
0-RTT PreKey & group-MRM fanout, and `DeleteAccount` cascade purges across
capabilities, authorized tokens, queued envelopes, and prekeys.

For `MultiRelayIsolationAndOfflineRecoveryIntegrationTests`: **heterogeneous
leg** — relayA = Sqlite (embedded Desktop exchange), relayB = Postgres
(standalone community relay, incl. `StopAsync()`/restart outage recovery). One
Postgres DB only — the schema landmine forbids two Postgres relays on one DB —
and it tests the dominant real-world topology.

**Acceptance:**
- [ ] Both named scenarios green end-to-end on real Postgres.
- [ ] Heterogeneous relay leg green incl. Postgres-relay restart.
- [ ] Per-test `ResetAsync()` isolation; Sqlite legs unchanged.

### S4 — `IRelayOpsSnapshot` under real gRPC traffic

With S3h wiring in place, resolve `IRelayOpsSnapshot` on the relay between RPC
phases and assert all four live counters via `TestPersonaNode` activity:
`ActiveSwarmCount`, `ActivePipeCount`, `NotificationSubscriberCount` (rises when
personas attach `SubscribeNotifications` drain streams, drops to 0 on
`StopDrainAsync`/dispose), and `RateLimitedDropCount` (tight
`AuthenticatedMemberRateLimiterOptions` under burst RPCs).

**Acceptance:**
- [ ] All four counters observed moving under real traffic — no synthetic pokes.

### S5 — H-1 transport-limit enforcement over real TLS 1.3

Boot a `TestRelayServer` with a tight `MaxReceiveMessageSize` (and
`MaxConcurrentConnections` if practical) via the S3h options passthrough; drive a
real gRPC client over the TOFU TLS 1.3 socket and assert an oversized frame is
rejected on the wire.

**Acceptance:**
- [ ] Oversized request rejected by the live listener; well-sized request still
      succeeds.

### S6 — P-3 lifecycle, wire-driven

Drive the pending-backlog lifecycle through real client onboarding — **not**
direct repository calls (repo behavior is already covered by
`PendingMailboxRegistrationContractTests` on both providers):

- `ApprovalRequired` + `AutoApproveLocalhost=false` + `MaxPendingRegistrations=2`.
- Two personas `RegisterMailbox` → `PendingApproval`; a third → `ResourceExhausted`
  over gRPC.
- A pending persona re-applies → still pending, `requested_at_utc` unchanged
  (the one direct-DB check retained — it proves the *wire re-request* didn't
  mutate it).
- `IExchangeRegistrationModerationService` approves persona 1 / rejects or blocks
  persona 2 → persona 1 completes `LinkRelayAsync`, publishes prekeys, exchanges
  E2EE chat; persona 2 gets `Unavailable`.
- `RelayPendingRegistrationPruner.SweepAsync()` purges expired pending rows
  (emitting `RelayPendingRegistrationsPrunedEvent`), preserves decided rows, and
  frees quota for persona 3.

**Acceptance:**
- [ ] Every stage asserted on both providers where the harness allows; decided
      rows and `requested_at_utc` verified intact.

### S7 — End-to-end `Percolator.Relay` operator + client lifecycle on Postgres

`Percolator.Relay`'s executable surface has never been booted against real
Postgres. Grant `InternalsVisibleTo` (or reference `Percolator.Relay`) and drive
`Program.RunAsync(argv, dictionaryEnv, ct)` through the full deployment
lifecycle against `PostgresIntegrationFixture`:

`init --out <dir>` (0400 keys + zkgroup params) → `identity` (derives
`RELAYIDENTITYID` from the public key alone) → `migrate` (DDL one-shot) →
`serve` (`SkipMigrations` + identity pin + `ApprovalRequired` + free loopback
port, backgrounded) → `healthcheck` → two `TestPersonaNode` clients onboard to
`PendingApproval` → `admin registrations list`/`approve <id>` through the real
DB-only `AdminComposition` → personas finish linking, pair via invite URL,
exchange an E2EE message → cancel serve token, assert exit 0.

**Acceptance:**
- [ ] One scenario covers the relay executable + Postgres + client stack
      together — zero duplicated harness wiring.

### S8 — Cleanup

- **Delete `ApplicationIntegrationTests/Infrastructure/` entirely**: stale
  `Percolator.Application2IntegrationTests.Infrastructure` namespace;
  `TestDateTimeProvider`/`TestPayloadSerializer` have zero references (dead
  code); merge `ProtobufProfileSerializerTests`'s two unique cases
  (`Deserialize_EmptySpan_ReturnsFailure`,
  `Serialization_Size_IsCompact_WellUnder1024Bytes`) into
  `Percolator.Infrastructure.Tests/Packaging/` and remove the folder.
- **Retire or repurpose `TestRelayServerPostgresSwitchTests`** once S3/S7 land —
  redundant as a boot smoke test unless repurposed to assert Postgres-specific
  composition invariants (e.g., `ILocalIdentityKeyStore` unregistered on the
  Postgres leg).

## 2. Sequencing

`S1 ✅ → S2 ✅ → S8a` (delete dead `Infrastructure/` — same cheap-cleanups
spirit) `→ S3h` (harness alignment — unblocks everything) `→ S3 → S4, S5, S6,
S7` (S4/S5 may slot inside S3-parameterized scenarios) `→ S8b` (retire switch
test last, once its coverage is subsumed).

## 3. Non-Goals

- No `Percolator.Relay`/Infrastructure production changes unless a test surfaces
  a real defect — then fix in its own commit.
- No new scenario authoring beyond what the listed slices require; this plan
  parameterizes, aligns, and instruments existing coverage.
- No schema changes — the unpartitioned-PK landmine is worked around by design
  (one Postgres DB per relay), not "fixed".
- No CI pipeline changes; `CI=true` fail-loud policy already exists in the
  fixture.

## 4. Verification

- `dotnet test Percolator.ApplicationIntegrationTests` — all Sqlite tests green;
  Postgres-gated tests green when Docker available, cleanly skipped otherwise.
- `dotnet test Percolator.Infrastructure.Tests` and
  `Percolator.Infrastructure.Postgres.Tests` — moved tests green in their new
  homes (the 3 pre-existing Infra env failures remain the only failures).
- `pwsh -File run-qms.ps1` stays green if any `Design.md`/`Requirements.md`
  text changes.
