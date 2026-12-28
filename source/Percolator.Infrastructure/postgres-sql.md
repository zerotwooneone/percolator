# PostgreSQL Relay Persistence & SQLite Extraction Plan (`postgres-sql.md`)

Planning document for splitting `Percolator.Infrastructure` into provider-specific persistence
deployables: a `Percolator.Infrastructure.Sqlite` assembly that owns all existing SQLite/SQLCipher
code, and a `Percolator.Infrastructure.Postgres` assembly that mirrors the persistence capabilities
consumed by exchange/relay hosts. Client/peer-only features do not require working Postgres
implementations.

## Refinement Status Gate
- [x] Lens 1: Scope & Feature Slice Framing (Status: Approved)
- [x] Lens 2: Onion Architecture & Primitive Obsession (Status: Approved)
- [x] Lens 3: Threat Modeling & Security Posture (Status: Approved)
- [x] Lens 4: High-Value, Low-Brittle Unit Test Design (Status: Approved)
- [x] Lens 5: Cross-Layer Infrastructure Alignment (Status: Approved)
- [x] Implementation Gate: UNLOCKED (All Lenses Approved)

---

## 1. Scope & Architectural Boundaries

### 1.1 In-Scope Capabilities

**Phase A — SQLite extraction (`Percolator.Infrastructure.Sqlite`)**
- Move every SQLite-coupled source file out of `Percolator.Infrastructure` into a new
  `Percolator.Infrastructure.Sqlite` assembly (full inventory in §5.1):
  `Persistence/` (DbContext, entities, all `Sqlite*`/`Sql*` repositories and CQRS
  query services, `SqliteDatabaseMigrator`, persistence workflows, stage-2 host factories),
  the `SqlCipher*` vault unlock machinery, and the SQLite-bound DI registration slices.
- `Percolator.Infrastructure` becomes provider-agnostic: transport endpoints and gRPC
  clients, crypto engines, serialization, event bus, plugins, and in-memory relay
  state remain; the entire SQLCipher vault unlock stack moves (§5.1).
- Namespaces stay unchanged (`Percolator.Infrastructure.Persistence`, etc.) to keep the
  move a mechanical `git mv`; only the assembly and csproj ownership change.

**Phase B — PostgreSQL relay persistence (`Percolator.Infrastructure.Postgres`)**
- New `PercolatorRelayDbContext` (Npgsql) covering only the exchange/relay schema
  surface (16 tables, §2 Relay Schema Surface).
- Working `Postgres*` adapters for every persistence port consumed by the five relay
  endpoints and relay-host composition roots (capability matrix in §2).
- `AddPercolatorRelayPostgresPersistence` DI slice that composes with the existing
  `AddPercolatorRelayServer` (unchanged; registers endpoints and in-memory stores).
- A `PostgresRelayDatabaseMigrator` for schema apply. The relay maintenance workers stay
  single and provider-agnostic in core — see §2 for the `PruneExpiredAsync` port
  additions that enable this.

### 1.2 Explicit Non-Goals
- **No working Postgres implementations for client/peer-only ports.** Vault key material,
  ratchet sessions, outbox/ingress spool, contacts, chat, file-transfer state, filter
  policies, settings, and all CQRS read-model query services stay SQLite-only. The
  Postgres assembly ships no adapters for them; a peer host that wires Postgres
  persistence fails fast at DI resolution rather than silently degrading.
- **No migration of existing user SQLite vaults** into Postgres and no dual-provider
  runtime for client personas.
- **No persistence for the exchange data-plane registries.** `InMemorySwarmTrackerRegistry`
  and `InMemoryTransferPipeBroker` are deliberately ephemeral peer-announce/brokering
  state; they stay in-memory on both providers.
- **No blob-in-DB storage.** `ILocalChunkStore` stays filesystem-backed
  (`LocalFileChunkStore` in core) on the relay.
- **No standalone relay executable.** A Postgres-backed relay server executable or
  container entrypoint is out of scope — this plan delivers the persistence assembly
  and DI slice consumed by existing host composition roots (`TestRelayServer`
  provider-switch path, `SimulatedRelayHost`, and any future standalone host).
- **No wire-contract changes.** Protobuf schemas, gRPC endpoints, and existing
  Domain/Application port signatures are untouched. The only contract additions are
  missing persistence seams (all in `Percolator.Domain.Delivery.Ports` alongside the
  existing relay repositories): `PruneExpiredAsync` on `IRelayPreKeyRepository` and
  `IRelayProfileRepository`, `IsIdentityKeyHostedAsync` on `IRelayPreKeyRepository`,
  and a new thin `IRelayAciIdentityKeyPinRepository`. `IRelayServerSecretParamsProvider`
  remaining in `Percolator.Infrastructure.Security` is a pre-existing **bounded
  exception**, not a pattern — new ports are placed in Domain.
- **No SqlCipher equivalent on Postgres.** Relay at-rest protection is a deployment
  concern (§3), not a connection interceptor.

---

## 2. Vertical Feature Slice Architecture

Relay capabilities are sliced by feature — each slice co-locates its port, current SQLite
adapter, Postgres adapter, and tables. Ports live in
`Percolator.Domain`/`Percolator.Application` (or core `Percolator.Infrastructure.Security`
for relay-host ports); signatures are unchanged except the additive seams called out
per-slice (§1.2).

### Feature Slice: Relay Mailbox & Queue
- **Ports**: `IRelayMailboxCapabilityStore`
- **Consumers**: `AuthenticatedRelayEndpoint`, `UnauthenticatedDeliveryEndpoint`,
  `IExchangeRegistrationModerationService` (mailbox provisioning path)
- **Current adapter**: `SqliteRelayMailboxCapabilityStore`
- **Postgres adapter**: `PostgresRelayMailboxCapabilityStore`
- **Tables**: `relay_mailbox_bindings`, `relay_mailbox_capabilities`,
  `relay_mailbox_authorized_tokens`, `relay_queued_envelopes`

### Feature Slice: Pre-Key Directory
- **Ports**: `IRelayPreKeyRepository` — gains
  `PruneExpiredAsync(DateTimeOffset cutoffUtc, CancellationToken) → Task<int>` returning
  the purged row count; the batched delete loop moves inside the adapter
- **Consumers**: `AuthenticatedRelayEndpoint`, `UnauthenticatedDeliveryEndpoint`,
  `RelayPreKeyDirectoryPruner`
- **Current adapter**: `SqliteRelayPreKeyRepository`
- **Postgres adapter**: `PostgresRelayPreKeyRepository`
- **Tables**: `relay_prekeys`, `relay_onetime_prekeys`, `relay_pq_onetime_prekeys`
- **Invariants**: OPK dispense must stay single-use and atomic (`DELETE ... RETURNING`
  on Postgres replaces the SQLite delete-and-return transaction). A **single**
  provider-agnostic `RelayPreKeyDirectoryPruner` stays in core — it calls the port's
  `PruneExpiredAsync` and publishes `RelayPreKeysPrunedEvent` post-commit; no
  `Postgres*Pruner` twin is created.

### Feature Slice: Profile Slots & Blob Delivery
- **Ports**: `IRelayProfileRepository` — gains
  `PruneExpiredAsync(DateTimeOffset cutoffUtc, CancellationToken) → Task<int>`;
  `ILocalChunkStore`
- **Consumers**: `UnauthenticatedDeliveryEndpoint`, `RelayProfileSlotPruner`,
  `RelayBlobRetentionPruner`
- **Current adapters**: `SqliteRelayProfileRepository`, `LocalFileChunkStore`
- **Postgres adapters**: `PostgresRelayProfileRepository`; `LocalFileChunkStore`
  remains shared in core (filesystem, provider-agnostic)
- **Tables**: `relay_profile_slots`
- **Workers**: a single provider-agnostic `RelayProfileSlotPruner` stays in core over
  `IRelayProfileRepository.PruneExpiredAsync`; `RelayBlobRetentionPruner` also stays
  in core (filesystem TTL/quota sweep, no DbContext dependency at all).

### Feature Slice: Anonymous Group Ledger
- **Ports**: `IRelayLedgerRepository`
- **Consumers**: `AnonymousGroupRelayEndpoint`
- **Current adapter**: `SqliteRelayLedgerRepository`
- **Postgres adapter**: `PostgresRelayLedgerRepository`
- **Tables**: `relay_ledger_epochs`, `relay_ledger_active_members`,
  `relay_ledger_pending_members`

### Feature Slice: Relay Identity & Signing
- **Ports**: `ILocalIdentityKeyStore` — the full six-method contract
  (`Get`/`Save`/`Rotate`/`Delete` identity + profile keys). `PostgresLocalIdentityKeyStore`
  implements the **entire** contract against `vault_identity_keys` — it is a plain
  key-value store keyed by `PublicIdentityId`, so every member is implementable with
  no `NotSupportedException` stubs (consistent with §1.2 fail-fast).
- **Consumers**: `AnonymousGroupRelayEndpoint` (commit-response signing),
  `AuthenticatedRelayEndpoint` (`GetRelayIdentity` proof-of-possession signing —
  required even with zero hosted groups)
- **Current adapter**: `SqliteLocalIdentityKeyStore`
- **Postgres adapter**: `PostgresLocalIdentityKeyStore`
- **Tables**: `vault_identity_keys` (relay identity rows only)

### Feature Slice: Registration & Moderation
- **Ports**: `IPendingMailboxRegistrationRepository`, `ILocalRelayAssociationRepository`
- **Consumers**: `AuthenticatedRelayEndpoint`,
  `ExchangeRegistrationModerationService` (Application layer, unchanged)
- **Current adapters**: `SqlitePendingMailboxRegistrationRepository`,
  `SqliteLocalRelayAssociationRepository`
- **Postgres adapters**: `PostgresPendingMailboxRegistrationRepository`,
  `PostgresLocalRelayAssociationRepository`
- **Tables**: `pending_mailbox_registrations`, `local_relay_associations`

### Feature Slice: Relay ZK & Credential Issuance
- **Ports**: `IRelayServerSecretParamsProvider` (Infrastructure-declared, bounded
  exception); new `IRelayAciIdentityKeyPinRepository` in
  `Percolator.Domain.Delivery.Ports` — a **thin persistence port** with exactly two
  members: `ValueTask<IdentityKey?> GetPinnedKeyAsync(PublicIdentityId aci, CancellationToken)`
  and `ValueTask<bool> TryPinAsync(PublicIdentityId aci, IdentityKey identityKey, CancellationToken)`
  (insert-if-absent; `true` = this call won the pin); plus
  `ValueTask<bool> IRelayPreKeyRepository.IsIdentityKeyHostedAsync(IdentityKey identityKey, CancellationToken)`
  for the first-sight hosted-key admission rule.
- **Core service**: `RelayAciProofOfPossessionService` (stays in core
  `Security/`) — single home for the Ed25519 PoP signature verification and the
  TOFU first-sight rule, consuming the two ports above. Today's
  `RelayAciIdentityKeyPinStore.VerifyProofOfPossessionAsync` is **not** extracted
  verbatim: it mixes crypto verification with persistence, reaches across slices
  into `db.RelayPreKeys`, and takes naked `ReadOnlyMemory<byte>`/`ulong`
  parameters — duplicating it per provider would fork security-critical crypto.
  The split keeps verification once in core and makes each provider implement
  only pin storage.
- **Consumers**: `AnonymousGroupRelayEndpoint`, `UnauthenticatedDeliveryEndpoint`,
  `AuthenticatedRelayEndpoint` (auth-credential issuance PoP binding)
- **Current adapters**: `RelayServerSecretParamsProvider`, `RelayAciIdentityKeyPinStore`
  (both in `Security/`, both DbContext-coupled → move to Sqlite project)
- **Postgres adapters**: `PostgresRelayServerSecretParamsProvider`,
  `PostgresRelayAciIdentityKeyPinRepository`
- **Tables**: `relay_server_secret_params`, `relay_aci_identity_key_pins`

### Feature Slice: Exchange Data Plane (ephemeral — stays in core)
- **Ports/stores**: `InMemorySwarmTrackerRegistry`, `InMemoryTransferPipeBroker`,
  `RelayEphemeralTokenStore`, `IUdpStunEndpointProvider`/`UdpStunResponderService`,
  `IAuthenticatedMemberRateLimiter`/`InMemoryAuthenticatedMemberRateLimiter`
- **Consumers**: `ExchangeSwarmTrackerEndpoint`, `ExchangeTransferPipeEndpoint`,
  both delivery endpoints
- **Postgres work**: none — ephemeral by design; parity means identical in-memory
  semantics, not persistence.

### Relay Schema Surface (Postgres `PercolatorRelayDbContext`, 16 tables)
`relay_prekeys`, `relay_onetime_prekeys`, `relay_pq_onetime_prekeys`,
`pending_mailbox_registrations`, `local_relay_associations`, `relay_profile_slots`,
`relay_ledger_epochs`, `relay_ledger_active_members`, `relay_ledger_pending_members`,
`relay_server_secret_params`, `relay_aci_identity_key_pins`,
`relay_mailbox_bindings`, `relay_mailbox_capabilities`,
`relay_mailbox_authorized_tokens`, `relay_queued_envelopes`,
`vault_identity_keys` (relay signing keys only).

### Client/Peer-Only Slices (SQLite-only — no Postgres adapters)
- **Vault crypto state**: `vault_signed_prekeys`, `vault_onetime_prekeys`,
  `vault_pq_signed_prekeys`, `vault_pq_onetime_prekeys`, `vault_used_prekey_base_keys`,
  `vault_ratchet_sessions`, `vault_sender_key_records`, `vault_sender_key_distributions`,
  `vault_group_credentials`, `vault_auth_credentials`, `vault_pending_handshakes`
- **Egress/Ingress ops**: `ops_outbox_jobs`, `ops_pending_ingress`
- **Peer knowledge**: `peer_contacts`, `peer_identity_key_pins`, `peer_contact_devices`,
  `peer_device_registrations`, `peer_mailbox_routing`, `peer_profiles`,
  `peer_profile_snapshots`, `peer_introduction_consents`
- **Client relay bookkeeping**: `relay_registrations`
- **Chat**: `chat_channels`, `chat_channel_members`, `chat_channel_payloads`,
  `chat_messages`, `chat_reactions`, `chat_message_mentions`, `chat_attachments`,
  `chat_group_invitations`, `chat_group_invitation_members`,
  `chat_unknown_group_messages`
- **File transfer**: `transfer_sessions`, `manifest_files`, `transfer_bitfields`,
  `filter_policies`, `filter_policy_blocked_peers`, `filter_policy_blocked_relays`,
  `transfer_session_certificates`, `transfer_session_recipients`,
  `transfer_session_selected_files`, `transfer_session_transport_contexts`,
  `transfer_session_direct_candidates`
- **App state**: `identity_profiles`, `local_devices`, `identity_settings`, `app_settings`
- **CQRS read models**: all `Sql*QueryService` types (chat, conversation list, group
  epoch/member/invitation, outbox, peer contact, persona relay, file transfer)
- **Workflows/pruners**: `Sqlite*DeletionWorkflow`, `OutboxRetentionPruner`

> Note: `Persistence/Entities/RelayEntities.cs` is mislabeled — `PeerDeviceRegistrationEntity`
> and `RelayRegistrationEntity` are client-side despite the filename. Split the file by
> consumer during extraction so relay and client entity sets are unambiguous.

### Common Subsystem Ports (unchanged, provider-agnostic)
`ICryptoEngine`, `IZkGroupVerifier`/`IZkProofEngine`/`IZkGroupCryptoOperations`
(`ZkgroupCryptographyService`), `IGroupWireCodec`, `IRelayHostingPolicyProvider`,
`ITransportCertificateProvider`, `IDateTimeProvider`, `IEventBus`/`IEventPublisher`/
`IEventSubscriber`, `IPortReservationService`.

### Ingress & Envelope Demuxing (unchanged)
`AuthenticatedRelayEndpoint`, `UnauthenticatedDeliveryEndpoint`,
`AnonymousGroupRelayEndpoint`, `ExchangeSwarmTrackerEndpoint`,
`ExchangeTransferPipeEndpoint`, `KestrelPeerTransportServer` — all consume ports only
and stay in core.

---

## 3. Threat Model & Privacy Invariants

### 3.1 Cryptographic & Blind-Relay Parity
- **Blind metadata parity**: relay tables store routing tokens/ACIs and sealed
  ciphertext only; Postgres parity MUST NOT add identity-linkable columns, join
  paths, or indexes that correlate `relay_aci_identity_key_pins` with mailbox
  bindings/routing tokens — the ACI→key pin is deliberately unlinked from
  mailbox identity (SQLite posture preserved).
- **Blinded locators stay opaque**: `relay_profile_slots.BlindedLocator` and
  routing tokens remain `bytea` blobs indexed for equality lookup only; no
  derivable/ordered semantics may be introduced (temporal-correlation defense —
  locators ratchet across epochs and must stay unlinkable).
- **Single PoP implementation**: Ed25519 proof-of-possession verification lives
  exactly once in core (`RelayAciProofOfPossessionService`) — providers implement
  only pin storage, so verification semantics cannot drift between SQLite and
  Postgres.

### 3.2 Secrets & Data at Rest
- **At-rest floor**: two data classes share the relay database. The 14 blind-relay
  tables hold only E2EE ciphertext, tokens, and metadata (queued envelopes,
  ledger ciphertexts, blinded locators) — opaque to the relay by design. The two
  root-secret tables — `vault_identity_keys` (relay signing private key) and
  `relay_server_secret_params` (zkgroup issuance root) — lose SQLCipher
  protection on Postgres. Deployment MUST supply disk/DB-level encryption (LUKS,
  TDE, or equivalent) — a hard requirement, not a feature flag. The recorded
  hardening direction for the two root-secret tables is **moving them out of
  Postgres into a secrets store/KMS** (the Signal Server pattern) — not
  column-level DB encryption.
- **Transport secrecy**: the relay↔Postgres link carries private keys and sealed
  envelopes — `PostgresRelayStorageOptions` MUST reject `SslMode=Disable`;
  `Require`/`VerifyFull` is the floor. The only escape hatch is an explicit
  opt-in flag (e.g. `AllowInsecureLoopback`) restricted strictly to loopback
  hosts (`127.0.0.1`, `::1`, `localhost`) that fails closed on any non-loopback
  host — required because stock `postgres` Testcontainers boot with `ssl=off`.
  Alternative: mount a test TLS cert in the Testcontainer so CI exercises the
  real TLS path.
- **Connection-string secrecy**: credentials come from configuration/environment
  only; `ToString()` is credential-redacted; secrets never appear in logs,
  exceptions, or `DbContext` diagnostics.
- **Privilege separation**: the migrator may run under a DDL-capable role, but
  the runtime connection string SHOULD carry a least-privilege role
  (SELECT/INSERT/UPDATE/DELETE on the relay schema only) so a compromised query
  path cannot alter schema.

### 3.3 Starvation & Concurrency Defenses
- **Pool exhaustion**: bounded `MaxPoolSize`, `TimeSpan`-typed command and
  connection timeouts; long sweeps (`PruneExpiredAsync`) batch internally rather
  than holding a connection open.
- **OPK double-spend**: one-time prekey dispense is a single atomic
  `DELETE ... RETURNING` (or `FOR UPDATE SKIP LOCKED` claim) — concurrent fetches
  cannot return the same row. Same invariant for PQ OPKs.
- **Group ledger epoch race**: SQLite's single-writer lock hid concurrent
  `CommitRosterMutation` races. `relay_ledger_epochs` keeps one row per
  `(ChannelId, RelayIdentityId)` with a `CurrentEpoch` counter — under Postgres
  MVCC two admins committing `N → N+1` concurrently would both read `N`.
  `PostgresRelayLedgerRepository` MUST enforce a compare-and-swap on the head
  row (`UPDATE ... SET CurrentEpoch = N+1 WHERE ... AND CurrentEpoch = N`,
  zero-affected-rows → conflict; or `SELECT ... FOR UPDATE` inside the commit
  transaction) and map `23505`/`40001` cleanly to `EPOCH_CONFLICT`.
- **First-sight TOFU race**: two concurrent credential issuances for a new ACI
  must not pin different keys — `relay_aci_identity_key_pins` enforces a unique
  ACI constraint with single-winner insert semantics (insert-if-absent, then
  read-and-compare), not read-then-write.
- **Moderation race**: `pending_mailbox_registrations` approve/deny transitions
  are atomic single-row updates guarded on expected status, so a double-decision
  or decide-after-decide cannot fork the outcome.
- **Mailbox quotas**: `PostgresRelayMailboxCapabilityStore` must port the
  existing queue-depth/capability caps verbatim — `relay_queued_envelopes`
  unbounded growth is a disk-starvation vector on the relay.
- **Registration spam**: unauthenticated registration intake stays behind
  `IAuthenticatedMemberRateLimiter` + moderation; dedup index on applicant
  routing token prevents queue-flooding.

### 3.4 Admission & Anti-Impersonation (unchanged surfaces)
- Ingress authentication (sealed-sender PoP, SPK admission, handshake gating) is
  endpoint logic and untouched by the split — no new unauthenticated write path
  is introduced; every Postgres adapter sits behind the same ports the endpoints
  already gate on.
- `IsIdentityKeyHostedAsync` resolves as a server-side `EXISTS` query
  (REPO-006) — never an in-memory scan of the prekey directory.

### 3.5 Injection & Operational Exposure
- EF Core parameterized queries everywhere; migrator DDL is fixed strings —
  no string-interpolated SQL identifiers.
- `log_statement`/slow-query logging on the Postgres side can record ciphertext
  and key material — ops guidance: enable statement logging only at WARN, never
  at parameter level, on the relay database.

---

## 4. High-Value Unit Testing Matrix

### 4.1 Test Architecture (3 tiers)
- **Tier 1 — Pure unit (no DB, no Docker)**: `PostgresRelayStorageOptions`
  validation/redaction, `RelayAciProofOfPossessionService` against fake ports,
  VO/mapping round-trips, domain-result mapping (`23505`/`40001` → `EPOCH_CONFLICT`),
  and **DI composition smoke tests**: (a) build a provider with
  `ValidateScopes = true, ValidateOnBuild = true` composing
  `AddPercolatorRelayServer` + `AddPercolatorRelayPostgresPersistence`, then resolve
  all five endpoints, both core pruners, and `IRelayDatabaseMigrator`;
  (b) assert client-only ports (e.g. `IRatchetSessionRepository`) are unregistered
  and fail fast at resolution.
- **Tier 2 — Adapter contract/parity (Testcontainers Postgres)**: a shared abstract
  contract suite per port, inherited once per provider — `Sqlite*` (in-memory) and
  `Postgres*`. Same inputs → same observable domain outcomes; the primary regression
  gate for Phase B. Lives in a dedicated `Percolator.Infrastructure.Postgres.Tests`
  project (or `[Category("Postgres")]`) so normal unit runs stay Docker-free.
  One shared Postgres container per assembly (`[SetUpFixture]`); each test isolates
  via a fresh database/schema or `TRUNCATE` — never a container per fixture.
  Docker is expected to be running in dev (verified: Docker Desktop 29.x on the
  primary workstation) — Tier 2/3 run locally. Missing-Docker policy: fail loudly
  when `CI=true`; skip with a clear message only if Docker is genuinely absent.
- **Tier 3 — Concurrency hazards (Testcontainers)**: parallel tasks against real
  Postgres for the races SQLite's single-writer lock masked (§3.3). Contenders are
  synchronized on a `Barrier`/`TaskCompletionSource` release gate — zero
  `Task.Delay` — so a "concurrent" test cannot false-green by serializing.

### 4.2 Coverage Matrix
| Test Category | Target | Verifies (Observable Behavior) | Low-Brittle Guarantee |
| :--- | :--- | :--- | :--- |
| Contract parity | Each `Postgres*` adapter vs `Sqlite*` twin via shared suite | Identical domain outcomes on identical inputs | Asserts port-level results only — no SQL, no internals |
| OPK atomic dispense | `PostgresRelayPreKeyRepository` | N concurrent dispenses of one OPK → exactly one winner; directory returns empty afterwards | Counts observable results, not lock mechanics |
| Epoch CAS | `PostgresRelayLedgerRepository` | Two concurrent commits at same epoch → one wins, loser gets `EPOCH_CONFLICT`; head row uncorrupted | Asserts domain result + final epoch value |
| TOFU pin race | `PostgresRelayAciIdentityKeyPinRepository` | Concurrent first-sight pins for one ACI → single winner; second writer sees pinned key | Asserts final pin row + both results |
| Moderation race | `PostgresPendingMailboxRegistrationRepository` | Concurrent approve+deny on one registration → single terminal state | Asserts final status via read port |
| Mailbox lifecycle | `PostgresRelayMailboxCapabilityStore` | Provision → enqueue → drain → purge transitions; quota boundary (at-capacity enqueue rejected, one below passes) | State-transition + boundary matrix |
| Timestamp precision | All adapters | `DateTimeOffset` round-trips within `timestamptz` µs precision — ticks→µs truncation is asserted explicitly, not assumed | Boundary values (sub-µs ticks), not format strings |
| Binary keys | `relay_*` composite `bytea` keys | 16-byte routing-token / 65-byte ciphertext keys round-trip and join correctly | Byte equality assertions |
| `uint`→`bigint` | Id/epoch/registration columns | `uint.MaxValue` round-trips; no silent truncation | Boundary values |
| Ledger transitions | `PostgresRelayLedgerRepository` | Epoch commit advances active/pending member sets correctly | Domain-level assertions |
| Migrator | `PostgresRelayDatabaseMigrator` | Second run is a no-op AND preserves data: seed rows across relay tables, re-run `MigrateAsync`, assert every seeded row survives intact (destructive-cleanup regression guard) | Schema-diff + row-survival assertions, not script text |
| DI composition | Relay host service collection | All 5 endpoints, both pruners, `IRelayDatabaseMigrator` resolve under scope validation; client-only ports (`IRatchetSessionRepository` etc.) fail fast when unregistered | Resolution outcome assertions — no mocking of the container |
| Pruning | Core pruners over Postgres adapters | `PruneExpiredAsync` removes expired rows only; one event per non-empty sweep; sweep continues past a failed batch | Row-count predicates; event via subscriber |
| PoP admission | `RelayAciProofOfPossessionService` | First-sight requires hosted key; re-sight w/ wrong key rejected; valid signature pins | Admission matrix on domain results — provider-agnostic fakes |
| Fault tolerance | Batch enqueue/drain paths | One poisoned envelope/row fails its item only; remaining batch completes | Asserts output set contains successes |
| Options gate | `PostgresRelayStorageOptions` | `SslMode=Disable` rejected; `AllowInsecureLoopback` fails closed on non-loopback; credentials redacted in `ToString()` | Validation matrix — pure VO tests, no server |

### 4.3 Banned Anti-Patterns (applies to all tiers)
- No private-method or SQL-text assertions; no mock invocation counts (idempotency
  is asserted via observable state, e.g. second dispense returns empty).
- No serialized-payload/string-equality assertions — assert domain results and
  persisted state.
- Concurrency tests assert outcome sets (one winner / final state), never
  scheduling or locking internals.

---

## 5. Cross-Layer Infrastructure Alignment

### 5.1 SQLite extraction inventory (moves to `Percolator.Infrastructure.Sqlite`)
- `Persistence/` — `PercolatorDbContext`, `Persistence/Entities/*.cs` (13 files,
  split `RelayEntities.cs` per §2 note), `Persistence/Repositories/` (~35 adapters),
  `Persistence/Queries/`, `Persistence/Workflows/`, `SqliteDatabaseMigrator.cs`,
  `Stage2HostFactory.cs`, `BaselineStage2HostFactory.cs`
- `Vault/` — the **entire** SQLCipher vault unlock stack moves; nothing in it is
  provider-agnostic: `SqlCipherDatabaseUnlockCoordinator`, `SqlCipherPragmaInterceptor`,
  `SqlCipherSchemaMigrator`, `MasterKeyHandle` (`Microsoft.Data.Sqlite` +
  `sqlite3_key`), `IDatabaseCanaryProbe`/`DatabaseCanaryProbe` (`SqliteConnection`),
  `IVaultEnvelopePacker`/`VaultEnvelopePacker` (Konscious Argon2id),
  `IHeaderStorage`/`ProtobufHeaderStorage`, `IDatabaseMigrator`/`NoOpDatabaseMigrator`,
  `VaultStorageOptions`, `DuressWipeHandler`. The only `Vault/` file staying in core
  is `AuthenticatedSession` (provider-agnostic `IAuthenticatedSession` host wrapper).
  Port abstractions already live in lower layers and are untouched:
  `IMasterKeyHandle` (`Domain.Security.Ports`), `IDatabaseUnlockCoordinator`,
  `IDuressWipeHandler`, `ISessionHostFactory`, `IAuthenticatedSession`
  (`Application.Ports`).
- `Security/` — `RelayServerSecretParamsProvider` moves wholesale. `RelayAciIdentityKeyPinStore`
  splits in Phase 0: its persistence half moves as
  `SqliteRelayAciIdentityKeyPinRepository`; its PoP verification logic stays in core
  as `RelayAciProofOfPossessionService` (§2). `IRelayServerSecretParamsProvider`
  stays in core; the new `IRelayAciIdentityKeyPinRepository` lives in
  `Domain.Delivery.Ports`.
- `Maintenance/` — `OutboxRetentionPruner` only (`ops_outbox_jobs`, client-side).
  `RelayPreKeyDirectoryPruner` and `RelayProfileSlotPruner` stay in core, refactored
  to consume `PruneExpiredAsync` on the relay ports instead of
  `IDbContextFactory<PercolatorDbContext>`; `RelayBlobRetentionPruner` is untouched
  (filesystem sweep).
- `Transport/Workers/DisappearingMessageEvictionWorker.cs` — client-side multi-table
  sweep (`chat_messages`/`chat_attachments`/`chat_channel_payloads` + blob deletes)
  that also violates REPO-001 (ambient scoped `PercolatorDbContext` ctor param);
  moves to the Sqlite assembly as an inherently EF-coupled worker. A follow-up may
  extract an `EvictExpiredAsync` port if a second provider ever needs the sweep.
- `DependencyInjection/` — `AddBootstrapInfrastructure` SqlCipher registrations,
  `AddVaultPersistenceInfrastructure`, and all `Sqlite*` registrations inside
  `AddSessionCoreInfrastructure`/`AddTransportInfrastructure` become extension slices
  on the Sqlite assembly; core keeps `AddPercolatorRelayServer` and non-persistence
  slices
- csproj deps moved: `Microsoft.EntityFrameworkCore.Sqlite.Core`,
  `SQLitePCLRaw.bundle_e_sqlcipher`, `Konscious.Security.Cryptography.Argon2`
- Sqlite csproj also carries `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` —
  `MasterKeyHandle` uses `unsafe` pointer spans (`Marshal.AllocHGlobal`,
  `WithKeySpan`) for the pinned master key

### 5.2 Postgres project layout (`Percolator.Infrastructure.Postgres`)
- `Persistence/PercolatorRelayDbContext.cs` — relay entities only, Npgsql config
- `Persistence/Entities/` — relay entity POCOs duplicated from the Sqlite set
  (dumb records; duplication preferred over a shared-entity kernel that would
  recouple the providers)
- `Persistence/Repositories/` — the 9 `Postgres*` adapters from §2
- `Persistence/PostgresRelayDatabaseMigrator.cs` implementing a dedicated
  `IRelayDatabaseMigrator` port (parameterless `MigrateAsync(CancellationToken)`).
  Do **not** reuse `IDatabaseMigrator` — its `MigrateAsync(IMasterKeyHandle, ...)`
  demands a SQLCipher key handle Postgres does not have, which would invite a fake
  or null `IMasterKeyHandle`. Schema apply is via **EF Core migrations**
  (`Database.MigrateAsync`) — decided over hand-rolled DDL so schema evolution
  stays generated from the `PercolatorRelayDbContext` model.
- New types live under the `Percolator.Infrastructure.Postgres.*` namespace;
  moved Sqlite types keep their existing namespaces.
- No `Maintenance/` folder — the single provider-agnostic relay pruners stay in core
  (§2) and bind to whichever relay repository implementation DI supplies
- `DependencyInjection/PostgresServiceCollectionExtensions.cs` —
  `AddPercolatorRelayPostgresPersistence(PostgresRelayStorageOptions)`
- `PostgresRelayStorageOptions` — strongly-typed connection options with validated
  bounds: non-empty `Host`/`Database`, `Port` in `1..65535`, `MaxPoolSize` > 0,
  `CommandTimeout` as `TimeSpan` (not raw seconds). Overrides `ToString()` to emit
  a credential-redacted rendering so options can never leak passwords into logs or
  exception messages.
- csproj: `Npgsql.EntityFrameworkCore.PostgreSQL` **10.0.4** (released 2026-11-20,
  ≥7 days old; 11.0.0 is ruled out — it requires EF Core 11). Note its EF Core
  floor is `Microsoft.EntityFrameworkCore >= 10.0.15`, while
  `Microsoft.EntityFrameworkCore.Sqlite.Core` is pinned `10.0.0` — Phase B must
  bump `Microsoft.EntityFrameworkCore.Sqlite.Core` to `10.0.15`+ so both
  providers resolve the same EF Core line in dual-provider hosts
  (`ApplicationIntegrationTests`). Project ref to `Percolator.Infrastructure`
  (core) only — never to Sqlite. Tests use `Testcontainers.PostgreSql`
  (latest stable ≥7 days old at implementation time).

### 5.3 Provider mapping deltas (audit each entity during implementation)
- Schema: the 16 relay tables land in the `public` schema with names verbatim —
  1:1 parity with the SQLite table names (decided over a dedicated `relay`
  schema; a dedicated schema can be revisited if the server later hosts more)
- `BLOB`/`HasColumnType("BLOB")` → `bytea` (Npgsql maps `byte[]` natively; drop the
  column-type overrides)
- `DateTimeOffset` ticks converters → native `timestamptz` (remove
  `ConfigureConventions` ticks mapping on the Postgres context)
- `Guid` → `uuid` (native Npgsql mapping)
- `uint` counters/ids (RegistrationId, DeviceId, PreKeyId, epochs) → `bigint` columns
  (Postgres has no unsigned integer types); domain values stay `uint`
- Composite keys on `byte[]` routing tokens → `bytea` composite keys (supported;
  verify index behavior on 16-byte tokens)
- In-memory test DB (`file:...?mode=memory&cache=shared`) → Testcontainers Postgres
  or a dedicated test database
- `SqlCipherPragmaInterceptor` → no equivalent; removed on the Postgres path

### 5.4 Composition & blast radius
- Relay host composition becomes: `AddPercolatorRelayServer(id)` (core) +
  `AddPercolatorRelayPostgresPersistence(options)` (Postgres) — replacing the manual
  per-host `AddDbContextFactory<PercolatorDbContext>` + `Sqlite*` registrations in
  `TestRelayServer`/`SimulatedRelayHost`.
- `PercolatorDbContext`/`Sqlite*` references exist in: `Percolator.Desktop`
  (`DesktopStage2SessionFactory`), `Percolator.Simulator` (`SimulatedRelayHost`,
  `SimulatedPersonaHost`, decorators), `Percolator.ApplicationIntegrationTests`
  (`TestRelayServer`, `TestPersonaNode`), `Percolator.Infrastructure.Tests`,
  plus `Percolator.Desktop.Tests`, `Percolator.Simulator.Tests`, and
  `Percolator.Infrastructure.Windows.Tests` (verified — all three touch
  `Sqlite*`/persistence types directly). Each consumer gains a
  `Percolator.Infrastructure.Sqlite` project reference; namespaces unchanged →
  no `using` edits expected.
- `Percolator.Infrastructure.Windows` references core only (SChannel certs) — untouched.
- `.sln`: add both projects under the `03 - Infrastructure` solution folder.
- `InternalsVisibleTo` (bidirectional need): **core** `Percolator.Infrastructure.csproj`
  adds `<InternalsVisibleTo Include="Percolator.Infrastructure.Sqlite" />` and
  `<InternalsVisibleTo Include="Percolator.Infrastructure.Postgres" />` so moved/new
  adapters keep reaching `internal` serializers/helpers (`IHeaderStorage`,
  storage serializers, `IVaultEnvelopePacker`) without widening them to `public`;
  the new **Sqlite** assembly re-declares the existing friend set
  (`Infrastructure.Tests`, `ApplicationIntegrationTests`, `Simulator`) for its own
  internals.
- Desktop keeps SQLite (self-hosted relay included); Simulator keeps SQLite relay
  by default — parametrize `TestRelayServer`/factory so integration suites can run
  the relay on Postgres for parity coverage.

### 5.5 Phased sequencing
0. **Phase 0 — Pre-Split Seam Prep** (in current assemblies, before any file moves):
   the split cannot compile as a pure `git mv` while non-`Persistence` files hold
   `IDbContextFactory<PercolatorDbContext>`/`PercolatorDbContext` couplings.
   - Add `PruneExpiredAsync` to `IRelayPreKeyRepository`/`IRelayProfileRepository`;
     rewire `RelayPreKeyDirectoryPruner`/`RelayProfileSlotPruner` onto the ports.
   - Split `RelayAciIdentityKeyPinStore` → `RelayAciProofOfPossessionService` (core)
     + `IRelayAciIdentityKeyPinRepository` port + `SqliteRelayAciIdentityKeyPinRepository`;
     add `IRelayPreKeyRepository.IsIdentityKeyHostedAsync`.
   - Rewire `GrpcSwarmTrackerClient` off raw `PercolatorDbContext`. Verified: the
     registration lookup is covered by `IRelayRegistrationRepository.GetAllAsync`,
     but `IRelayMailboxCapabilityStore` has no member returning the local
     mailbox-binding row — add a narrow read member on
     `IRelayMailboxCapabilityStore` for that lookup in this phase.
   - Move `DisappearingMessageEvictionWorker` to the Sqlite slice (§5.1).
   - Gate: no file outside `Persistence/`/`Vault/` references `PercolatorDbContext`.
1. **Phase A**: create `Percolator.Infrastructure.Sqlite`, `git mv` files, fix project
   refs/solution — build green with zero behavior change (compiler-verified move).
2. **Phase B**: create `Percolator.Infrastructure.Postgres`, `PercolatorRelayDbContext`,
   the 9 adapters, `IRelayDatabaseMigrator`/`PostgresRelayDatabaseMigrator`, DI slice.
3. **Phase C**: provider-selection in relay hosts; `TestRelayServer` provider switch;
   parity test suite on Testcontainers (loopback-only `AllowInsecureLoopback`
   opt-in or a mounted test TLS cert — §3.2).

### 5.6 Port → Adapter Coverage Audit (Lens 5)
Every service a relay host resolves, and who supplies it:

| Resolved service | Supplied by | Notes |
| :--- | :--- | :--- |
| `IRelayMailboxCapabilityStore` | Postgres adapter | Mailbox & Queue slice |
| `IRelayPreKeyRepository` (+ `PruneExpiredAsync`, `IsIdentityKeyHostedAsync`) | Postgres adapter | Pre-Key Directory slice |
| `IRelayProfileRepository` (+ `PruneExpiredAsync`) | Postgres adapter | Profile Slots slice |
| `IRelayLedgerRepository` | Postgres adapter | Group Ledger slice |
| `ILocalRelayAssociationRepository` | Postgres adapter | Registration & Moderation |
| `IPendingMailboxRegistrationRepository` | Postgres adapter | Registration & Moderation |
| `ILocalIdentityKeyStore` | `PostgresLocalIdentityKeyStore` | Full 6-method contract |
| `IRelayServerSecretParamsProvider` | `PostgresRelayServerSecretParamsProvider` | Bounded Infrastructure-port exception |
| `IRelayAciIdentityKeyPinRepository` | `PostgresRelayAciIdentityKeyPinRepository` | New `Domain.Delivery.Ports` port |
| `IRelayDatabaseMigrator` | `PostgresRelayDatabaseMigrator` | New dedicated port — not `IDatabaseMigrator` |
| `IExchangeRegistrationModerationService` | `ExchangeRegistrationModerationService` (Application) | Consumes pending-registration port |
| `RelayAciProofOfPossessionService` | Core (new) | Crypto once, ports for storage |
| `RelayEphemeralTokenStore`, `InMemorySwarmTrackerRegistry`, `InMemoryTransferPipeBroker`, `InMemoryAuthenticatedMemberRateLimiter` | Core in-memory | Deliberately ephemeral |
| `ZkgroupCryptographyService`, `SignalCryptoEngine`, `ProtobufGroupWireCodec`, `NativeSealedSenderAdapter` | Core engines | Provider-agnostic |
| `ILocalChunkStore` | `LocalFileChunkStore` (core) | Filesystem blobs |
| `IUdpStunEndpointProvider`/`UdpStunResponderService`, `ITransportCertificateProvider`, `IRelayHostingPolicyProvider`, `IDateTimeProvider`/`TimeProvider`, `IEventBus` trio, `PublicIdentityId`, `ILogger` | Core / host composition | Unchanged |
| Relay pruners (`RelayPreKeyDirectoryPruner`, `RelayProfileSlotPruner`), `RelayBlobRetentionPruner` | Core hosted workers over ports | Single provider-agnostic set |

### 5.7 Transient-Data & Excision Audit
- `relay_queued_envelopes` — **lazy expiry, not a pruner**: read paths filter
  `ExpiresAtUtc > now` and writes evict overflow rows; `PostgresRelayMailboxCapabilityStore`
  MUST port identical semantics (a background sweeper is not required).
- `relay_prekeys`/`relay_profile_slots` — covered by the two core pruners.
- `pending_mailbox_registrations`, `relay_ledger_pending_members` — no TTL sweep
  exists today (bounded by rate limiting/moderation; pending members persist
  until accepted or removed, matching upstream Signal semantics). Recorded as a
  conscious decision: no new pruner in v1; revisit if registration spam grows.
- **Excised on the Postgres path**: no ambient scoped `DbContext` registration —
  relay endpoints consume ports only, so `AddPercolatorRelayPostgresPersistence`
  registers `IDbContextFactory<PercolatorRelayDbContext>` and adapters, nothing
  else (the ambient scoped-context pattern in the SQLite client slices is not
  carried over).
- **Excised from core in Phase A**: all `PercolatorDbContext`/`Sqlite*` DI
  registrations, `AddVaultPersistenceInfrastructure`, SqlCipher bootstrap
  registrations, `Stage2HostFactory`/`BaselineStage2HostFactory`, both
  persistence-coupled `Security/` stores, `OutboxRetentionPruner`,
  `DisappearingMessageEvictionWorker`, all of `Persistence/` and `Vault/`
  (except `AuthenticatedSession`).
- **Protobuf parity**: untouched — no `.proto` changes anywhere in this plan.
