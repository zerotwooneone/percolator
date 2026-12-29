# ApplicationIntegrationTests — Provider-Parity Hardening Plan

Branch: `feature/app-integration-tests` (off `main` @ `96bfd9f1`, post-`feature/relay` merge).

## 0. Current State

The relay wave left this project in good shape: `TestRelayServer` boots and tears
down through the real `RelayStartupWorkflow`/`RelayShutdownWorkflow`, and
`PostgresIntegrationFixture` (a `[SetUpFixture]` over
`PERCOLATOR_TEST_POSTGRES_CS` else Testcontainers `postgres:17-alpine`) gives the
assembly one shared Postgres with per-test `TRUNCATE` isolation.

Gaps this plan closes:

- No full-system `Scenarios/*` runs against Postgres — Sqlite only. The gRPC →
  endpoint → Postgres → drain → swarm/pipe hot path has never been exercised
  end-to-end on the production provider.
- Two pure-infrastructure tests are mis-homed here instead of the infrastructure
  test projects that own their fixtures.
- `TestRelayServerPostgresSwitchTests` self-ignores unless
  `PERCOLATOR_TEST_POSTGRES_CS` is set manually — it should consume the shared
  fixture.
- P-3 (`MaxPendingRegistrations` + `PendingRegistrationTtl`, landed on `main`)
  has endpoint + unit coverage but no cross-provider integration lifecycle test.
- `IRelayOpsSnapshot` counters and H-1 Kestrel/gRPC transport limits are verified
  only through in-memory calls, never under real wire traffic.

Key enabler: `TestRelayServer` already accepts an optional
`PostgresRelayStorageOptions` — provider parameterization is a matter of passing
`PostgresIntegrationFixture.RequirePostgres()` plus `ResetAsync()` per test, no
harness changes required.

## 1. Work Slices

### S1 — Rewire `TestRelayServerPostgresSwitchTests` to the shared fixture *(quick win)*

Replace the manual `PERCOLATOR_TEST_POSTGRES_CS` env check + `Assert.Ignore` with
`PostgresIntegrationFixture.RequirePostgres()`. The test then runs under the
shared Testcontainers/externally-managed Postgres instead of silently skipping on
any run that happens to have Docker.

**Acceptance:**
- [x] No `Assert.Ignore` / env-var read in the test body; uses `RequirePostgres()`
  and `ResetAsync()`.
- [x] Test executes (not skipped) when Docker is available; still skips correctly
  when it is not.

### S2 — Re-home misplaced infrastructure tests

- `Infrastructure/PooledRelayDbContextFactoryIntegrationTests.cs` →
  `Percolator.Infrastructure.Postgres.Tests` (adjacent to `PostgresFixture`,
  `PostgresRelayCompositionTests`); switch it to the existing
  `PostgresFixture`/`PostgresRelayTestDbFactory` support types.
- `Infrastructure/BlobRootInitializerIntegrationTests.cs` → merged into the
  existing `Percolator.Infrastructure.Tests/Plugins/BlobStorage/FileSystemBlobRootInitializerTests.cs`
  (its missing-root and orphan-sweep cases were already covered there; the one
  unique case — a `.blob` committed through the real `LocalFileChunkStore`
  surviving the sweep — was ported over).

**Acceptance:**
- [x] Both files moved, namespaces updated, all tests green in their new homes.
- [x] `ApplicationIntegrationTests/Infrastructure/` keeps only the genuinely
  application-level fixtures (`ProtobufProfileSerializerTests`, test-support
  types).

### S3 — Provider-parameterized full-system scenario *(highest value)*

Parameterize `FullSystemGroupAndSwarmLifecycleIntegrationTests` over
`{Sqlite, Postgres}`: each `[TestFixture]` instance passes either the in-memory
Sqlite options or `PostgresIntegrationFixture.RequirePostgres()` to
`TestRelayServer`, calling `ResetAsync()` in `SetUp` for the Postgres leg. If the
scenario is slow enough that doubling it is a CI burden, apply the same pattern
to `MultiRelayIsolationAndOfflineRecoveryIntegrationTests` instead — pick the
faster of the two.

**Acceptance:**
- [ ] At least one complete scenario runs green end-to-end on real Postgres.
- [ ] Per-test `ResetAsync()` guarantees isolation; no cross-test row bleed.
- [ ] Sqlite leg remains the default and stays green.

### S4 — `IRelayOpsSnapshot` under real gRPC traffic

During an active scenario leg (transfer pipe + swarm presence + a rate-limit
trip), resolve `IRelayOpsSnapshot` from the relay's service provider *between*
RPC phases and assert the aggregate counters moved: pipe/swarm/rate-limit
counters rise during activity and drain back when the phase ends. The snapshot
contract (aggregate-only, no per-identity fields) is already locked by
`RelayOpsSnapshotContractTests`; this proves the counters are actually wired to
live traffic.

**Acceptance:**
- [ ] At least two distinct counters observed incrementing under real RPC load
  and decrementing on teardown/quiesce — no synthetic pokes at the stores.

### S5 — H-1 transport-limit enforcement over real TLS 1.3

Boot a `TestRelayServer` with a tight `MaxReceiveMessageSize` (and separately
`MaxConcurrentConnections` if practical), then drive a real gRPC client over the
TOFU TLS 1.3 socket and assert an oversized frame is rejected on the wire
(`ResourceExhausted`/`Internal` per gRPC semantics) — proving
`ApplyTransportLimits`/`ApplyGrpcLimits` reach Kestrel, not just the options
object.

**Acceptance:**
- [ ] Oversized request rejected by the live listener; appropriately-sized
  request still succeeds (no false-positive clamp).

### S6 — P-3 lifecycle across providers

Full pending-backlog lifecycle on both providers (fixture-parameterized like S3):
fill to `MaxPendingRegistrations` → next applicant gets `ResourceExhausted` →
re-registration of a pending applicant does not refresh `requested_at_utc` →
`RelayPendingRegistrationPruner` (or direct `PruneStalePendingRegistrationsAsync`)
removes expired `PendingApproval` rows while preserving
`Approved`/`Rejected`/`Blocked` → capacity re-opens for a new applicant.

**Acceptance:**
- [ ] Every stage asserted against the database on both Sqlite and Postgres.
- [ ] Decided rows verified intact after prune; `requested_at_utc` verified
  unchanged after a re-request.

## 2. Sequencing

`S1 → S2` (cheap cleanups) `→ S3` (the headline coverage) `→ S4, S5, S6` in any
order — S4/S5 may slot inside the S3-parameterized scenario where convenient.

## 3. Non-Goals

- No changes to `Percolator.Relay` production code (unless a test surfaces a
  real defect — then fix in its own commit).
- No new scenario authoring; this plan parameterizes and instruments existing
  coverage.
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
