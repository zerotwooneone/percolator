# Percolator.Infrastructure.Postgres

Spec: [design-spec](../spec/design-spec.md)

## 1. Purpose and Layer Boundary

`Percolator.Infrastructure.Postgres` is the PostgreSQL persistence-provider deployable (`net10.0`) for the dedicated multi-tenant relay. It realizes the relay-host persistence ports (`IRelayMailboxCapabilityStore`, `IRelayPreKeyRepository`, `IRelayProfileRepository`, `IPendingMailboxRegistrationRepository`, and the relay ledger/association/pin stores) behind Npgsql + EF Core, so a standalone relay host can run a durable operational database without the client-vault SQLCipher surface (realizing [`DEP-INFRA-SEGREGATION-ROLE`](../Percolator.Infrastructure/Requirements.md#1-segregation-role-and-boundary-constraints); encapsulating [`SOUP-NPGSQL-RELAY-DATAPATH`](../soup/npgsql.md#31-active-functional--capacity-envelope) and [`SOUP-NPGSQL-TLS-TRANSPORT`](../soup/npgsql.md#31-active-functional--capacity-envelope)).

- **In Scope:** `PercolatorRelayDbContext` relay entity mappings, the squashed EF Core schema migration, `PostgresRelayStorageOptions` + `AddPercolatorRelayPostgresPersistence` composition root, and the Postgres realizations of the shared relay contracts (capability store, pre-key repository, profile repository, pending-registration store, ledger stores).
- **Out of Scope:** The local persona vault and embedded relay provider (`Percolator.Infrastructure.Sqlite`); cryptographic math engines, gRPC endpoints, notification brokers, and hosted pruners (inward `Percolator.Infrastructure`); relay secret-file loading (the config-file providers live in inward `Percolator.Infrastructure`); UI.

---

## 2. Architectural Invariants and Encapsulation

This deployable inherits [`INV-ADAPTER-HYDRATION-BOUNDARY`](../Percolator.Infrastructure/Design.md#2-architectural-invariants-and-encapsulation) and [`INV-VERTICAL-PERSISTENCE-SLICES`](../Percolator.Infrastructure/Design.md#2-architectural-invariants-and-encapsulation) from inward `Percolator.Infrastructure`, and realizes the shared relay decisions [`DEC-RELAY-DRAIN-TOKEN-DIGEST`](../Percolator.Infrastructure/Design.md#3-key-technical-design-choices), [`DEC-RELAY-ENVELOPE-TTL`](../Percolator.Infrastructure/Design.md#3-key-technical-design-choices), [`DEC-RELAY-ENVELOPE-PRUNING`](../Percolator.Infrastructure/Design.md#3-key-technical-design-choices), and [`DEC-RELAY-MAILBOX-NOTIFICATION-BROKER`](../Percolator.Infrastructure/Design.md#3-key-technical-design-choices) through the provider-agnostic contract suite shared with the SQLite provider.

1. **`INV-PG-OPERATIONAL-SCHEMA-ONLY` (Zero Private Key Material at Rest):** The relay schema holds operational state only — queued envelopes, mailbox capabilities, hosted pre-key public halves, profiles, and ledger rows. Relay root secrets (the Ed25519 signing pair and zkgroup server secret parameters) are never written to any table; they arrive only from deployment-mounted files via the inward config-file providers (realizing [`DEC-RELAY-ROOT-SECRET-EXCLUSION`](../Percolator.Infrastructure/Design.md#3-key-technical-design-choices)). Schema changes that would introduce key material are rejected at review.
2. **`INV-PG-ENCRYPTED-DB-LINK` (Fail-Closed Transport Encryption):** `PostgresRelayStorageOptions` defaults to `SslMode.Require` and rejects `SslMode.Disable` unless `AllowInsecureLoopback` is set *and* the host is loopback — a non-loopback plaintext link can never be composed. `ToString()` emits a credential-redacted rendering so options can never leak the password into logs or exception messages.
3. **`INV-PG-RELAY-SCHEMA-PARITY` (Verbatim Snake-Case Relay Schema):** Relay table and column names are verbatim `snake_case` parity with the SQLite relay model (`public` schema), so the shared contract suite exercises identical logical behavior on both providers and query/migration diffs stay mechanical.

---

## 3. Key Technical Design Choices

1. **`DEC-PG-NATIVE-TYPE-MAPPING` (Native PostgreSQL Types over Emulated Column Encodings):**
   - *Design Choice:* `Guid` maps to native `uuid`, `byte[]` to `bytea`, `DateTimeOffset` to `timestamptz` (no ticks converters), and `uint` to `bigint` — the engine's own types give index-optimized ordering and zero conversion overhead on the relay hot path.
   - *Rejected Alternative:* Mirroring the SQLite provider's `BLOB(16)` GUID and integer-ticks conventions would waste index space and add per-row conversion cost with no portability gain — provider type mappings are deliberately provider-idiomatic.
2. **`DEC-PG-SQUASHED-INITIAL-MIGRATION` (Single Squashed Relay Schema Migration):**
   - *Design Choice:* The entire 13-table operational surface is produced by one squashed `InitialRelaySchema` migration plus the model snapshot; pre-release schema changes regenerate this migration rather than accumulating an additive migration chain.
   - *Rejected Alternative:* A growing additive chain of migrations before any production deployment — dead churn with no upgrade history to preserve. Once the schema ships, changes switch to additive migrations.
3. **`DEC-PG-FAILCLOSED-OPTIONS` (Fail-Closed Connection Validation at Composition):**
   - *Design Choice:* `PostgresRelayStorageOptions.Validate()` runs both inside `BuildConnectionString()` and inside `AddPercolatorRelayPostgresPersistence`, so a malformed composition (empty host/database/username, out-of-range port, non-positive pool/timeout, or `SslMode.Disable` off-loopback) throws at startup rather than on first query (realizing [`INV-PG-ENCRYPTED-DB-LINK`](#2-architectural-invariants-and-encapsulation)).
   - *Rejected Alternative:* Lazy validation on first connection (a misconfigured relay advertises itself healthy until the first tenant operation fails) or accepting `SslMode.Disable` unconditionally (exposes queued-envelope and routing-token traffic on the wire).
4. **`DEC-PG-CONTRACT-PARITY-VERIFICATION` (Shared Contract Suite over Provider-Specific Tests):**
   - *Design Choice:* Provider behavior is verified primarily by the provider-agnostic contract suite (`*ContractTests` abstracting over `CreateStoreAsync`), so semantics such as drain-token digest verification, decided-registration latching, TTL enforcement, and batched envelope pruning cannot silently diverge between SQLite and Postgres realizations. Provider-specific tests cover only what the contract cannot reach (physical digests, expiry columns, table inventory).
   - *Rejected Alternative:* Duplicated per-provider test bodies — the same drift mechanism that let the two capability stores' notification machinery diverge before the broker extraction.
