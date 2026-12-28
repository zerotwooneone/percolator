# Postgres Relay Hardening & Root-Secret Removal (`postgres-sql.md`)

Follow-up plan to the completed Phase 0–C split (Phases 0/A/B/C landed on `sql-split`
through `2e28a686`). This document **replaces** the original plan — it assumes the
split exists and covers only the remaining hardening: dead-schema removal, the tail of
the multi-instance `23505` work, Signal-parity mailbox hardening, and moving relay root
secrets off the operational database (Signal `ZkConfig` parity).

## Refinement Status Gate
- [x] Lens 1: Scope & Feature Slice Framing (Status: Approved — drafted)
- [x] Lens 2: Onion Architecture & Primitive Obsession (Status: Approved — drafted)
- [x] Lens 3: Threat Modeling & Security Posture (Status: Approved — drafted)
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design (Status: Approved — drafted)
- [x] Lens 5: Cross-Layer Infrastructure Alignment (Status: Approved — drafted)
- [ ] Implementation Gate: LOCKED (pending human review)

---

## 0. Verified Baseline (researched on `sql-split` @ `2e28a686`)

Do not re-plan work that already landed. Verified by direct code inspection:

| Claim | Verified state |
| :--- | :--- |
| `IRelayLedgerRepository.SaveAsync` returns `Task<DomainResult>` | ✅ done — strictly-advancing CAS `current_epoch < new_epoch` on both providers; Postgres guard-miss → `DomainErrorCodes.EpochConflict`; Sqlite `SqliteException 19` → same |
| `EpochConflict` reaches gRPC | ✅ done — `AnonymousGroupRelayEndpoint` maps to `StatusCode.Aborted` (3 sites); Tier-3 test asserts the `DomainResult` channel, not EF types |
| `relay_queued_envelopes.ordinal` identity | ✅ done — `UseIdentityByDefaultColumn()`, migration `20261228061803_QueuedEnvelopeOrdinalIdentity`; verified `is_identity=BY DEFAULT` via psql |
| Capability-row insert-if-absent | ✅ done — `RegisterDeviceAsync`/`LinkDeviceAsync` use `INSERT ... ON CONFLICT DO NOTHING`; authorized-token ring uses `INSERT ... SELECT max+1` + bounded 23505 retry |
| Pending-reg `SaveAsync` upsert | ✅ done — `INSERT ... ON CONFLICT DO UPDATE` preserves `requested_at_utc` |
| `relay_mailbox_bindings` on Postgres | ⚠ present but **dead** — only `PercolatorRelayDbContext` DbSet/config/migrations reference it; zero repositories touch it (client-side `SqliteRelayRegistrationRepository` owns it on Sqlite) |
| `DrainToken` at rest | ⚠ stored **raw** in `relay_mailbox_capabilities.drain_token` on both providers; `VerifyDrainTokenAsync` does `FixedTimeEquals` on raw bytes |
| `GetDrainTokenAsync` callers | ✅ **zero production callers** — only `SqliteRelayMailboxCapabilityStoreTests` (2 sites), `SimulatorNotifyingRelayCapabilityStoreDecorator` forward, fakes, contract tests. Safe to delete from the port |
| `relay_queued_envelopes.expires_at_utc` | ⚠ `DateTimeOffset?` nullable on **both** providers; only the `EnqueueEnvelopeAsync(account, record)` overload can write null (zero production callers — tests/fakes/decorator only). All domain VOs (`MailboxEnvelope`, `MultiRecipientMailboxItem`) carry non-null expiry. Lazy read-filter `ExpiresAtUtc == null \|\| > now` at 2 sites/store. **No expiry index** — only `(OwnerIdentityId, DeviceId)` composite |
| `ILocalIdentityKeyStore` on relay path | ✅ only `AuthenticatedRelayEndpoint` (pub+priv, nullable param) and `AnonymousGroupRelayEndpoint` (priv only, required) consume it. `PostgresLocalIdentityKeyStore` exists solely to feed them |
| `relay_server_secret_params` on Postgres | ⚠ `PostgresRelayServerSecretParamsProvider` persists generated `ServerSecretParams` in Postgres — root secret in operational DB |
| `UpdateStatusAsync` (pending regs) | ⚠ tracked load-then-save on **both** providers — cross-instance moderation decisions lost-update silently |
| `ShuffleQueue` | ✅ real (Simulator chaos controller, `SimulatorNotifyingRelayCapabilityStoreDecorator` — bound to Sqlite `PercolatorDbContext` only). Postgres `BY DEFAULT` identity permits explicit ordinal UPDATEs, so permutation semantics are preserved |
| Sqlite schema evolution | ✅ `SqliteDatabaseMigrator` = `GenerateCreateScript` + `IF NOT EXISTS` + `EnsureMissingColumnsAsync`; no EF migrations on Sqlite |
| `IRelayServerSecretParamsProvider` port | `Percolator.Infrastructure/Security/` — bounded Infrastructure-port exception (see §1.3) |
| Endpoint ctor optionality | `AuthenticatedRelayEndpoint` takes `ILocalIdentityKeyStore?` (null → `FailedPrecondition` at call time); `AnonymousGroupRelayEndpoint` requires it |

### 0.1 Data lifecycle premise (frees the migration policy)

There are **no deployed users and no production data** — a single dev DB that will be
deleted on the next schema change. Therefore:

- **No backwards compatibility, no data migration, no backfills anywhere.** Any
  `UPDATE ... WHERE expires_at_utc IS NULL`-style backfill is explicitly excised
  (Postgres and Sqlite).
- **Migration policy: squash-and-regenerate.** Whenever a ticket changes the
  `PercolatorRelayDbContext` model, delete `Percolator.Infrastructure.Postgres/Migrations/`
  wholesale and re-scaffold a single `InitialRelaySchema` — never hand-author an
  incremental `AlterColumn`/`DropTable` migration. Command (dotnet-ef global tool;
  the design-time factory hardcodes a connstring, so `--connection` overrides):
  ```
  rm -rf source/Percolator.Infrastructure.Postgres/Migrations
  dotnet ef migrations add InitialRelaySchema -p source/Percolator.Infrastructure.Postgres \
      -o Migrations --connection "Host=localhost;Database=x;Username=x;Password=x"
  ```
- Sqlite needs zero migrator changes: `GenerateCreateScript + IF NOT EXISTS` creates
  the new shape on fresh files; the dev deletes old files.

---

## 1. Scope & Architectural Boundaries

### 1.1 In-Scope Capabilities

1. **Dead-schema removal + concurrency tail** — drop `relay_mailbox_bindings` from
   Postgres; finish pending-registration atomicity (status-guarded update); audit the
   epoch CAS channel end-to-end (already verified — assertion-only follow-up).
2. **Signal-parity mailbox hardening** — `DrainToken` stored as `SHA-256(token)` on
   both providers; mandatory message TTL (`expires_at_utc` non-null, 30-day default)
   plus an expiry index on `relay_queued_envelopes`.
3. **`IRelaySigningKeyProvider`** — narrow relay-signing port; rewire the two relay
   endpoints; Sqlite thin adapter delegating to `ILocalIdentityKeyStore`; delete
   `PostgresLocalIdentityKeyStore` and `vault_identity_keys` from Postgres.
4. **`ZkConfig`-parity secret providers** — config/mounted-secret-file implementations
   of `IRelaySigningKeyProvider` **and** `IRelayServerSecretParamsProvider`; Postgres
   drops `relay_server_secret_params` → final surface is **13 operational tables**.

### 1.2 Explicit Non-Goals (preserved)
- No splitting Desktop's SQLite database into separate peer and relay DB files.
- No churn of string-typed port IDs (`PendingMailboxRegistrationEntity.RelayId`,
  `LocalRelayAssociationEntity.RelayId`, `QueueId`) across Domain/Application.
- No protobuf wire-schema or gRPC-contract changes.
- No `GetDrainTokenAsync` replacement — the member is deleted outright (it has no
  production callers; nothing legitimately needs the raw token back from the store).
- No rotation/key-management story for configured secrets (no hot-reload in v1 —
  providers load once at host startup; rotation = redeploy).
- No schema-shape changes on Sqlite beyond `expires_at_utc` nullability + index and the
  drain-token hash column semantics (columns stay bytea/BLOB-compatible; no table
  rebuilds — see §3.4).
- No standalone relay executable/container entrypoint — composition stays inside
  existing roots (`TestRelayServer`, `SimulatedRelayHost`, future host).

### 1.3 Port-placement rule (Lens 2)
New ports go to `Percolator.Domain` — `IRelaySigningKeyProvider` lands in
`Percolator.Domain.Identities.Ports` beside `ILocalIdentityKeyStore` (its VOs —
`PublicIdentityId`, `IdentityKey`, `EphemeralPrivateKey` — are all Domain types).
`IRelayServerSecretParamsProvider` in `Percolator.Infrastructure.Security` remains the
pre-existing bounded exception, **not** a pattern. The config-file providers are
provider-agnostic (no Npgsql) and live in `Percolator.Infrastructure/Security/` so any
relay host can compose them; only the Sqlite-delegating adapter and the deleted
`Postgres*` types are provider-bound.

---

## 2. Target Relay Schema Surface (Postgres — 13 tables)

Drops: `relay_mailbox_bindings` (client-only bookkeeping, dead), `vault_identity_keys`
(signing key moves to deployment secrets), `relay_server_secret_params` (zkgroup root
secret moves to deployment secrets).

| # | Table | Notes |
| :--- | :--- | :--- |
| 1 | `relay_prekeys` | hosted prekey bundles — **public keys + signatures only** (identity key, signed-prekey public + signature, PQ last-resort public + signature) |
| 2 | `relay_onetime_prekeys` | OPK public halves only, `SKIP LOCKED` dispense |
| 3 | `relay_pq_onetime_prekeys` | PQ OPK public halves + signatures only |
| 4 | `pending_mailbox_registrations` | decided-latch moderation rows |
| 5 | `local_relay_associations` | relay↔account association |
| 6 | `relay_profile_slots` | hosted profile slots, TTL index exists |
| 7 | `relay_ledger_epochs` | group ledger head, CAS epoch |
| 8 | `relay_ledger_active_members` | member set |
| 9 | `relay_ledger_pending_members` | pending member set |
| 10 | `relay_aci_identity_key_pins` | TOFU pins |
| 11 | `relay_mailbox_capabilities` | **drain_token becomes SHA-256 digest** |
| 12 | `relay_mailbox_authorized_tokens` | UAK ring (cap 10) |
| 13 | `relay_queued_envelopes` | **expires_at_utc non-null + indexed** |

Sqlite `PercolatorDbContext` keeps everything it has today (self-hosted relay + persona
vault share the file; `vault_identity_keys`/`relay_server_secret_params` stay there —
deployment-secret providers are for the dedicated Postgres relay only, while the
Sqlite path gains the DrainToken-hash and TTL parity behaviors).

---

## 3. Threat Model & Privacy Invariants (deltas only)

### 3.1 Drain credentials at rest
- Today `drain_token` is a raw 32-byte bearer token in `relay_mailbox_capabilities`;
  a read-only DB dump (backup, replica, stolen volume) yields a credential that
  permanently drains/deletes a mailbox until rotation.
- Store `SHA256(drain_token)`; verify by hashing the presented token and comparing with
  `CryptographicOperations.FixedTimeEquals`. A dump then yields only digests — 256-bit
  preimage space makes plain SHA-256 sufficient (tokens are 32-byte CSPRNG output, not
  user passwords — no KDF needed; mirrors Signal's server-side credential hashing).
- **Non-linkable**: hash is computed per-write inside each store; the digest is itself
  random and reveals nothing beyond its own row.

### 3.2 Secrets & data at rest — residual boundary
- After D-6, Postgres holds **zero root private keys**: relay Ed25519 signing pair and
  zkgroup `ServerSecretParams` come from mounted secret files (Signal `ZkConfig` parity:
  root secrets live in deployment config, never the operational DB).
- After D-6 Postgres holds **zero private key material of any kind** — verified against
  the entity shapes: `relay_prekeys` / `relay_onetime_prekeys` /
  `relay_pq_onetime_prekeys` store only public halves and signatures (clients keep
  every private pre-key in their local SQLite `vault_*_prekeys` tables). The
  relay never impersonates hosted ACIs — it only dispenses their published public
  bundles.
- TLS-to-Postgres stays mandatory anyway (`PostgresRelayStorageOptions` already fails
  closed — envelopes and routing tokens remain sensitive metadata); disk encryption
  remains a deployment requirement for the queued-payload tables. No new secret
  category enters the DB.
- Secret files: strict length validation (Ed25519 key = 32 bytes; params bounded by
  `ServerSecretParamsBytes` maxLength 4096), read buffers zeroized after VO
  construction, `ToString()`/logging redact every secret field, file ACL is a
  deployment concern (0600 / mounted secret).

### 3.3 Starvation & concurrency invariants (carried forward, tightened)
- **Decided latch**: `pending_mailbox_registrations` decisions are one-way
  (PendingApproval → Approved/Rejected/Blocked — all service transitions originate at
  PendingApproval, verified in `ExchangeRegistrationModerationService`). Guarded
  `UPDATE ... WHERE status = PendingApproval` makes a racing second decision a no-op
  instead of silently overwriting; the `SaveAsync` upsert guard
  `WHERE status = PendingApproval` stops a stale save resurrecting a decided row.
- **Mandatory TTL**: unbounded `NULL` expiry disappears — every queued envelope
  carries `expires_at_utc` (30-day default when the caller omits one, matching
  Signal's mandatory message TTL in `MessagesDynamoDb`/`FoundationDbMessageStore`).
  The expiry index makes lazy pruning/quota accounting cheap on large queues.
- **Ordinal permutation** (`ShuffleQueue`, Simulator-only): `BY DEFAULT` identity
  permits explicit UPDATE values, so the two-phase sentinel permutation survives; no
  regression.

### 3.4 Atomicity rules each ticket must preserve
- Every check-then-write on shared tables stays single-statement or guarded-retry —
  the process-local semaphores (`_registerLock`, `_enqueueLock`) are intra-instance
  optimizations, never the concurrency mechanism.
- `23505` on a contention path maps to retry-or-conflict `DomainResult`, never an
  unhandled `DbUpdateException`.

---

## 4. Testing (deltas to the C-1 suite)

- **Contract suite** (`Percolator.Infrastructure.Postgres.Tests/Contracts/`): all new
  behaviors land as shared asserts on the abstract bases so Sqlite+Postgres prove
  parity: decided-latch (D-2), drain-token digest-at-rest + verify round-trip +
  rotation window (D-3), non-null expiry + default TTL + expired filtering (D-4).
- **Raw-column assertions**: DrainToken digest and TTL defaults read the physical row
  via each fixture's context factory (assert stored bytes == `SHA256(token)`, not the
  token) — the suite already exposes per-provider context factories.
- **Tier-1** (`Options/`): `RelaySecretsOptions` validation tests (missing file →
  `InvalidOperationException`, wrong length, redacted `ToString`, identity-mismatch
  rejection); `ConfigFile*` provider round-trips over temp files.
- **Tier-3** (`Concurrency/`): epoch CAS already asserts `DomainResult` — no change
  needed; add a moderation-race test only if it stays Barrier-gated and
  outcome-set-asserting (no `Task.Delay`).
- **Composition** (`Composition/`): after D-6 assert `ILocalIdentityKeyStore` is
  **not** resolvable on the Postgres slice and `IRelaySigningKeyProvider` is (via the
  test-registered provider); `PostgresFixture` TRUNCATE list drops the 3 dead tables.
- Deletions: `LocalIdentityKeyStoreContractTests` loses its Postgres fixture in D-6;
  `GetDrainTokenAsync` assertions removed in D-3.

---

## 5. Tickets (ordered — each independently committable, suite green after each)

Decisions are pinned so implementation is mechanical; where a choice existed it has
been made and recorded. Line numbers are at `2e28a686` — they will drift; anchor on
symbol names.

### D-0 — QMS spec sync (spec-first, before any code)
**Why**: QMS Workflow A Principle 1 — design inputs precede outputs. D-3/D-4/D-5/D-6
introduce a new DEP-level port and new security invariants.
- Brief entries in `Percolator.Infrastructure/Requirements.md` and
  `Percolator.Infrastructure/Design.md`, plus `Percolator.Domain/Design.md` for the
  port, covering: `IRelaySigningKeyProvider` (narrow relay-signing port),
  `DrainToken` stored as `SHA-256` digest at rest, mandatory envelope TTL (30-day
  default, `expires_at_utc` non-null + indexed), and config-file relay root secrets
  (`ZkConfig` parity — no private key material in the operational DB).
- No `SYS-*` changes — no new black-box capability; this is hardening + port surgery
  on existing capabilities.

### D-1 — Drop `relay_mailbox_bindings` from Postgres
**Why**: dead client-side table; verified zero repository references
(`grep -rn "RelayMailboxBinding" Percolator.Infrastructure.Postgres/` hits only
DbSet/config/generated migrations).
- Delete `RelayMailboxBindingEntity` (`Persistence/Entities/RelayEntities.cs`),
  `DbSet<RelayMailboxBindingEntity>` (DbContext :35), and its `modelBuilder.Entity`
  block (:165).
- Squash-regenerate per §0.1: `rm -rf Migrations/` + `dotnet ef migrations add
  InitialRelaySchema ... --connection ...` → verify `Up()` no longer creates
  `relay_mailbox_bindings`.
- Remove `relay_mailbox_bindings` from the `PostgresFixture` TRUNCATE list (:83).
- **Verify**: full Postgres.Tests green; `psql \dt` shows the table absent after a
  fresh `database update`.

### D-2 — Pending-registration decided latch
**Why**: `UpdateStatusAsync` load-then-save loses cross-instance moderation races
(both racers read `Pending`, last commit silently wins). All service transitions
originate from `PendingApproval` (verified — `ExchangeRegistrationModerationService`
Approve/Reject/Block call sites), so `status = PendingApproval` is the correct latch.
- `PostgresPendingMailboxRegistrationRepository.UpdateStatusAsync` → single-statement:
  ```csharp
  await db.PendingMailboxRegistrations
      .Where(p => p.RelayId == relayIdStr && p.ApplicantRoutingToken == identityBytes
          && p.Status == (int)RegistrationModerationStatus.PendingApproval)
      .ExecuteUpdateAsync(s => s
          .SetProperty(p => p.Status, (int)status)
          .SetProperty(p => p.DecidedAtUtc, DateTimeOffset.UtcNow), ct);
  ```
- `SaveAsync` upsert gains the latch guard — append to the existing `DO UPDATE`:
  `WHERE pending_mailbox_registrations.status = 0`.
- `SqlitePendingMailboxRegistrationRepository` parity: `UpdateStatusAsync` → the same
  guarded `ExecuteUpdateAsync` (translates on Sqlite); `SaveAsync` gains
  `if (existing.Status != (int)RegistrationModerationStatus.PendingApproval) return;`
  before mutating (same observable latch — including inside the retry path).
- Port signature stays `Task` — a guarded no-op on a decided row is the intended
  latch, not an error (record as a commit finding).
- **Verify**: contract asserts on both providers — decide → re-`SaveAsync` a
  Pending-shaped record leaves the decided row; `UpdateStatusAsync` on a decided row
  is a no-op; a second decision attempt does not flip the first.

### D-3 — Hash `DrainToken` at rest (both providers)
**Why**: §3.1 — dump must not yield a usable drain credential.
- Pin: `SHA256.HashData(drainToken.Span)` → `byte[32]`; the column keeps the name
  `drain_token` (digest is a storage detail — no migration, no rename).
- Postgres write sites: capability VALUES (~:138) and tracked updates (~:176,
  ~:255/:262) — persist `SHA256(drainToken)`. Compare sites (~:156-163,
  `VerifyDrainTokenAsync` ~:400-402): hash the *presented* token, then
  `FixedTimeEquals` on the 32-byte digests.
- Sqlite write/compare sites: ~:116-125, ~:137, ~:207, ~:348-350 — identical changes.
- Delete `GetDrainTokenAsync` (zero production callers — verified): port member
  (:44), both impls (Postgres ~:405-421, Sqlite ~:353-369), decorator forward
  (`SimulatorNotifyingRelayCapabilityStoreDecorator` :180), both
  `FakeRelayMailboxCapabilityStore`s (Tests + Windows.Tests), the two
  `SqliteRelayMailboxCapabilityStoreTests` assertions (:74, :197), and contract usage
  in `RelayMailboxCapabilityStoreContractTests`.
- **Verify**: contract asserts the physical `drain_token` bytes equal
  `SHA256(token)` (read via the fixture's context factory) and differ from the raw
  token; register→verify→rotate-with-`existingDrainToken` round-trips on both
  providers.

### D-4 — Mandatory envelope TTL + expiry index (both providers)
**Why**: §3.3 — `NULL` expiry = immortal queue rows; lazy pruning has no index.
- `RelayQueuedEnvelopeEntity.ExpiresAtUtc` → non-nullable `DateTimeOffset` in both
  `RelayEntities.cs` files; `entity.HasIndex(e => e.ExpiresAtUtc)` added to both
  `relay_queued_envelopes` configs.
- New shared constant — `Percolator.Domain/Delivery/RelayMailboxDefaults.cs`:
  `public static class RelayMailboxDefaults { public static readonly TimeSpan
  DefaultEnvelopeTtl = TimeSpan.FromDays(30); }`
- Write paths: `MailboxEnvelope`/`MultiRecipientMailboxItem` carry non-null expiry —
  pass through unchanged; only the record-overload `EnqueueEnvelopeAsync` (zero
  production callers) defaults
  `ExpiresAtUtc = record.EnqueuedAtUtc + RelayMailboxDefaults.DefaultEnvelopeTtl`.
  `ephemeral` enqueues roll back before insert — unaffected.
- Read paths: collapse `e.ExpiresAtUtc == null || e.ExpiresAtUtc > now` →
  `e.ExpiresAtUtc > now` — **2 sites per store** (Postgres ~:907/:1083,
  Sqlite ~:885/:1046).
- Squash-regenerate per §0.1 (the scaffolded `InitialRelaySchema` emits
  `expires_at_utc timestamptz NOT NULL` + the index directly — no backfill, no
  `AlterColumn`).
- Sqlite: **no migrator change** — `GenerateCreateScript` emits `NOT NULL` on fresh
  files; the dev deletes old files (§0.1 — no backfill).
- **Verify**: contract — record-overload enqueue lands `expires_at_utc ≈
  enqueued_at_utc + 30d` non-null on both providers; expired rows are filtered;
  a fresh `database update` shows the non-null column and index (`\d
  relay_queued_envelopes`).

### D-5 — `IRelaySigningKeyProvider` + endpoint rewire
**Why**: endpoints need 2 of 6 members and never `ProfileKey`/mutations — a narrow
port unblocks dropping `vault_identity_keys` from Postgres.
- New port `Percolator.Domain.Identities.Ports.IRelaySigningKeyProvider`
  (§1.3; XML docs mirror `ILocalIdentityKeyStore`'s `EphemeralPrivateKey` ownership/
  zeroization contract):
  ```csharp
  Task<IdentityKey?> GetSigningPublicKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default);
  Task<EphemeralPrivateKey?> GetSigningPrivateKeyAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default);
  ```
- `LocalIdentityStoreRelaySigningKeyProvider` — thin delegating adapter over
  `ILocalIdentityKeyStore`, placed in `Percolator.Infrastructure/Security/`
  (provider-agnostic — usable by Sqlite compositions, `TestRelayServer`, and
  `SimulatedRelayHost`).
- Rewire — `AuthenticatedRelayEndpoint`: `_identityKeyStore` (`ILocalIdentityKeyStore?`,
  :49/:68) → `IRelaySigningKeyProvider signingKeyProvider` **required, no default**
  (fixes anti-shortcut invariant #1 — the optional `ILocalIdentityKeyStore?` param is
  itself a violation); rename call sites (:100, :103, :245, :746, :754); delete the
  null-provider branches — the `null`-key `FailedPrecondition`/`Internal` checks
  stay (provider returning null for an unprovisioned identity is still valid).
  `AnonymousGroupRelayEndpoint`: field/param → `IRelaySigningKeyProvider` (required,
  :33/:60); call site :567.
- **Out of scope (decision)**: `AuthenticatedRelayEndpoint`'s optional
  `IRelayServerSecretParamsProvider?`/`ZkgroupCryptographyService?` (:69-70, gated to
  `Unimplemented` at :703) stay optional — every relay must answer `GetRelayIdentity`
  PoP so the signing provider is truly mandatory, whereas zkgroup credential
  issuance is a legitimate optional capability in unit fixtures.
- Registrations:
  - `SqliteServiceCollectionExtensions` (beside :208 `ILocalIdentityKeyStore`) — add
    `services.AddSingleton<IRelaySigningKeyProvider, LocalIdentityStoreRelaySigningKeyProvider>()`.
  - `AddPercolatorRelayPostgresPersistence` — **keep** `ILocalIdentityKeyStore →
    PostgresLocalIdentityKeyStore` (:37) and **add** `IRelaySigningKeyProvider →
    LocalIdentityStoreRelaySigningKeyProvider` (delegates over it — table drops in
    D-6).
  - `SimulatedRelayHost` (:337) — `builder.Services.AddSingleton<IRelaySigningKeyProvider>(
    new LocalIdentityStoreRelaySigningKeyProvider(identityKeyStore))`.
  - `TestRelayServer` (:150) — `services.AddSingleton<IRelaySigningKeyProvider>(
    new LocalIdentityStoreRelaySigningKeyProvider(relayKeyStore))`.
- Test stubs: `AnonymousGroupRelayEndpointTests.StubKeyStore` (:60) shrinks to the
  2-member port; `AuthenticatedRelayEndpointTests.CreateSut` (:79) currently relies
  on the optional default — must now pass a stub `IRelaySigningKeyProvider`.
- **Verify**: endpoint suites green; `PostgresRelayCompositionTests` asserts
  `IRelaySigningKeyProvider` resolves; full build green.

### D-6 — Config-secret providers + drop root-secret tables (13-table surface)
**Why**: §3.2 — `ZkConfig` parity: root secrets come from deployment config, not the
operational DB.
- `RelaySecretsOptions` (`Percolator.Infrastructure/Security/RelaySecretsOptions.cs`):
  `SigningPrivateKeyFile`, `SigningPublicKeyFile`, `ServerSecretParamsFile`
  (string paths), optional `ExpectedRelayIdentityId` (`PublicIdentityId?`).
  `Validate()` eagerly: files exist/readable; contents sniffed — try raw bytes
  first, then UTF-8 base64; keys strict at exactly 32 bytes (raw-vs-base64 is
  unambiguous by length); params validated **structurally** via
  `SignalCrypto.DeserializeServerSecretParams` under each encoding rather than
  by length (a base64 params blob fits the raw 1–4096 window, so length sniffing
  would misdecode it — found in D-6 review); all read buffers zeroized after VO
  construction; when
  `ExpectedRelayIdentityId` is set, `RelayRegistration.DeriveRelayIdentityId(pub)`
  must equal it. `ToString()` emits **paths only** — never contents (paths are not
  secrets).
- `ConfigFileRelaySigningKeyProvider : IRelaySigningKeyProvider` — singleton, loads
  once at construction into cached `EphemeralPrivateKey`/`IdentityKey`; derives
  `_relayIdentityId = RelayRegistration.DeriveRelayIdentityId(pub)`; both getters
  return null when the requested identity differs.
- `ConfigFileRelayServerSecretParamsProvider : IRelayServerSecretParamsProvider` —
  caches `ServerSecretParamsBytes`; `GetOrCreateAsync` returns it when
  `ExpectedRelayIdentityId` is unset or matches, else throws
  `InvalidOperationException` (fail loud — never generates; the `GetOrCreate` name
  no longer fits — deferred rename recorded as a finding, not churned now).
- `services.AddConfigFileRelaySecrets(RelaySecretsOptions)` — extension in
  `Percolator.Infrastructure/Security/`; `options.Validate()` eagerly, then
  registers both providers as singletons.
- **Pinned key-handling invariants for `ConfigFileRelaySigningKeyProvider`**:
  - *Clone on read* — `GetSigningPrivateKeyAsync` must return a **freshly cloned
    `EphemeralPrivateKey`** per call: callers own and `Zeroize()`/`Dispose()` the
    returned copy (existing `ILocalIdentityKeyStore` contract, carried onto the new
    port's XML docs), so returning the singleton's cached buffer would let the first
    RPC zeroize the provider's key. The cached master copy is cloned per call and
    itself zeroized only on provider disposal.
  - *Pub/priv consistency* (**decision made**): the vendored `Signal.Interop` exposes
    `Ed25519Sign`/`Ed25519Verify` but **no sk→pk derivation** (verified against the
    dll's exported names — `Ed25519KeyPair`, `Ed25519Sign`, `Ed25519Verify` only),
    so **both key files are required** and the provider asserts
    `Ed25519Verify(pub, probe, Ed25519Sign(priv, probe))` on a fixed probe message at
    construction — a mismatched pair throws before the host binds. No new crypto
    primitive is added.
- `AddPercolatorRelayPostgresPersistence`: remove the `ILocalIdentityKeyStore` (:37),
  `PostgresRelayServerSecretParamsProvider`/`IRelayServerSecretParamsProvider`
  (:39-40), and D-5 `IRelaySigningKeyProvider` registrations — the composition root
  supplies them (`AddConfigFileRelaySecrets` in production, doubles in tests).
  Missing registration fails at endpoint resolve — fail-fast by design; fix the
  stale `PostgresRelayStorageOptions` doc comment ("carries private key material" —
  no longer true; envelopes/routing tokens remain sensitive → TLS still mandatory).
- Delete: `PostgresLocalIdentityKeyStore`,
  `PostgresRelayServerSecretParamsProvider`
  (`Persistence/Repositories/`), `VaultIdentityKeyEntity`
  (`Persistence/Entities/VaultIdentityKeyEntity.cs`),
  `RelayServerSecretParamsEntity` (`RelayEntities.cs` :109-114), both DbSets
  (:23, :33) + their `modelBuilder.Entity` blocks (`vault_identity_keys` ~:49-,
  `relay_server_secret_params`). Squash-regenerate per §0.1 — the fresh
  `InitialRelaySchema` emits exactly the 13 tables.
- `TestRelayServer` Postgres path: `IRelaySigningKeyProvider` already lands in D-5
  over `InMemoryRelayIdentityKeyStore`; add a private nested
  `InMemoryRelayServerSecretParamsProvider` (mirrors `InMemoryRelayIdentityKeyStore`
  at :258 — caches one `ServerSecretParamsBytes` generated via
  `ZkgroupCryptographyService.GenerateServerSecretParams`; `GetOrCreateAsync`
  returns it). Sqlite path untouched.
- `Postgres.Tests/TestSupport/`: add `InMemoryRelaySigningKeyProvider` +
  `InMemoryRelayServerSecretParamsProvider` doubles; `PostgresFixture` TRUNCATE list
  drops `vault_identity_keys` and `relay_server_secret_params`;
  `LocalIdentityKeyStoreContractTests` loses its Postgres fixture;
  `PostgresRelayCompositionTests.BuildProvider` registers the doubles — assert
  `ILocalIdentityKeyStore` is **unresolvable** while
  `IRelaySigningKeyProvider`/`IRelayServerSecretParamsProvider` resolve.
  `PostgresRelayCompositionTests` also exercises `AddConfigFileRelaySecrets`
  end-to-end against temp key/params files — the extension is library-only until a
  standalone host exists (§1.2) but must not be dead code.
- **Verify**: `psql \dt` shows exactly the 13 tables; full suite green; Tier-1
  options/provider tests (missing file, wrong length, `ToString` paths-only,
  mismatched-pair probe rejection, identity mismatch) pass;
  `TestRelayServerPostgresSwitchTests` (env-gated) boots the Postgres path.

---

## 6. Sequencing & Blast Radius

Order: **D-0 → D-1 → D-2 → D-3 → D-4 → D-5 → D-6** — spec sync first, schema cleanup next, behavioral
hardening middle, port/secret surgery last (D-5 keeps `PostgresLocalIdentityKeyStore`
alive so D-6 is a pure deletion+registration swap).

| Root | Impact |
| :--- | :--- |
| `AddPercolatorRelayServer` (core) | unchanged — endpoints still `TryAddScoped`; ctor param types change only |
| `AddPercolatorRelayPostgresPersistence` | D-5 adds `IRelaySigningKeyProvider`; D-6 removes key/secret-provider registrations |
| `SqliteServiceCollectionExtensions` (vault slice) | D-5 adds `IRelaySigningKeyProvider`; `ILocalIdentityKeyStore`/`SqliteRelayServerSecretParamsProvider` stay for self-hosted relay |
| `SimulatedRelayHost` | D-5 wraps `SqliteLocalIdentityKeyStore`; provisioning flow (lines ~235-266) untouched |
| `TestRelayServer` | D-5 wraps `InMemoryRelayIdentityKeyStore`; D-6 Postgres path swaps to wrapper + in-memory params provider |
| `DesktopStage2SessionFactory` / persona path | **untouched** — zero relay references; `ILocalIdentityKeyStore` remains the vault port |
| `Percolator.Application` consumers of `ILocalIdentityKeyStore` (PreKeyMaintenance, Handshake*, GroupLifecycle, etc.) | **untouched** — persona-side only |

**Residual risk notes for review**: D-6 removes the only code path that could write
`vault_identity_keys`/`relay_server_secret_params` on Postgres — a host composing
`AddPercolatorRelayPostgresPersistence` without secret providers fails at endpoint
construction (intended). `EphemeralPrivateKey` copies out of the config provider are
caller-zeroized per the existing port contract.

---

## Implementation Gate
**LOCKED** — do not implement until reviewed. Approving this document authorizes
tickets D-0 through D-6 in order, one commit per ticket, with a critical-review
findings section recorded per commit (continuing the Phase 0–C convention).
