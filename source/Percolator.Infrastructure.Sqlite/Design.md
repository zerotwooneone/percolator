# Percolator.Infrastructure.Sqlite

Spec: [design-spec](../spec/design-spec.md)

## 1. Purpose and Layer Boundary

`Percolator.Infrastructure.Sqlite` is the SQLCipher-encrypted SQLite persistence-provider deployable (`net10.0`). It realizes the domain persistence ports for both the local persona vault (`PercolatorDbContext` over SQLCipher) and the embedded/self-hosted relay surface, and owns the vault unlock lifecycle, schema migration chain, and two-stage session-host factories (realizing [`DEP-INFRA-SEGREGATION-ROLE`](../Percolator.Infrastructure/Requirements.md#1-segregation-role-and-boundary-constraints); encapsulating [`SOUP-SQLCIPHER-AT-REST-ENCRYPTION`](../soup/sqlcipher.md#31-active-functional--capacity-envelope)).

- **In Scope:** Vault unlock coordination (`percolator.header` twin-slot envelope, Argon2id passphrase KDF, `IMasterKeyHandle`, duress re-initialization, cipher-activation canary probe), versioned schema migration (`IDatabaseMigrator` chain), `PercolatorDbContext` entity mappings and value converters, vertical write repositories and CQRS read-model query services, two-stage session host factories (`BaselineStage2HostFactory`, `Stage2HostFactory`), the SQLite realization of the relay-host persistence ports, and the `SqliteInfrastructureServiceCollectionExtensions` registration slices.
- **Out of Scope:** Cryptographic math engines, wire serialization, gRPC transport endpoints, and the in-memory event bus (inward `Percolator.Infrastructure`); the dedicated-relay persistence provider (`Percolator.Infrastructure.Postgres`); operating-system-specific APIs and UI reactive state.

---

## 2. Architectural Invariants and Encapsulation

This deployable inherits [`INV-ADAPTER-HYDRATION-BOUNDARY`](../Percolator.Infrastructure/Design.md#2-architectural-invariants-and-encapsulation) and [`INV-VERTICAL-PERSISTENCE-SLICES`](../Percolator.Infrastructure/Design.md#2-architectural-invariants-and-encapsulation) from inward `Percolator.Infrastructure`; its `Persistence/` layout is the primary realization of the vertical-slice rule.

1. **`INV-VAULT-ENCRYPTED-ONLY` (Zero Plaintext Vault Connections):** Every `PercolatorDbContext` vault connection must be created through the SQLCipher interceptor path — master key applied via native `sqlite3_key` before any schema or data statement — and cipher activation must be proven by the canary probe before the vault is admitted into the authenticated session host. There is no plaintext-SQLite fallback path for persona vaults (enforcing the [`SOUP-SQLCIPHER`](../soup/sqlcipher.md#32-unused-and-prohibited-capabilities-fda-ots-guidance-va2) prohibited-capability boundary).
2. **`INV-STAGE2-HOST-ISOLATION` (Two-Stage DI Host Isolation):** The pre-unlock bootstrap container registers only Stage 1 vault unlock services. `PercolatorDbContext`, domain repositories, query services, event bus singletons, and background workers exist exclusively inside the authenticated session host created *after* the database key is verified and schema migrations succeed — composed by the executable's `ISessionHostFactory` from this deployable's fine-grained `IServiceCollection` registration slices (`AddBootstrapInfrastructure` → `AddVaultPersistenceInfrastructure` → `AddSessionLifecycleInfrastructure` → …). `#session-lock`

---

## 3. Key Technical Design Choices

1. **`DEC-PINNED-SQLITE-KEY` (Zero OS Keyring Persistence & Pinned Master Key + Native `sqlite3_key`):**
   - *Design Choice:* The SQLCipher master key (`IMasterKeyHandle`) is never stored in OS credential vaults (DPAPI/Keychain) or passed in connection strings (realizing [`DEP-INFRA-VAULT-ENCRYPTION`](../Percolator.Infrastructure/Requirements.md#2-allocated-responsibilities)). It is unwrapped in memory from `percolator.header` during Stage 1 unlock, held in 32 bytes of unmanaged memory (`Marshal.AllocHGlobal`) invisible to GC relocation and dumps, and applied to each SQLite connection inside an EF Core connection interceptor via the native C-API `SQLitePCL.raw.sqlite3_key` using the SQLCipher 4 raw-key form `x'<64-hex>'` (67 ASCII bytes formatted into a `stackalloc byte[67]` buffer zeroized in `finally`) — since the key is already Argon2id-stretched at unlock, the raw-key form skips SQLCipher's 256,000-iteration PBKDF2 derivation and the key never enters SQL statement text. The allocation is freed and cryptographically zeroized upon session lock or disposal. `#session-lock`
   - *Rejected Alternative:* Passing hex keys via connection strings (which leaves uncollectable immutable `string` copies on the managed heap) or persisting keys in OS keyrings.
2. **`DEC-TWIN-SLOT-DURESS-HEADER` (Constant-Size Twin-Slot Header for Plausible Deniability):**
   - *Design Choice:* The vault header always serializes both a master key slot and a duress slot; when no duress passphrase is set, the duress slot is populated with CSPRNG noise so file size and entropy are indistinguishable from an active duress configuration. Entering the duress passphrase cryptographically shreds the vault before initializing a clean decoy database.
   - *Rejected Alternative:* A variable-size header or an absent duress slot when unset — either leaks whether a duress credential is configured, destroying the plausible-deniability property the header exists to provide.
3. **`DEC-BIG-ENDIAN-BLOB-UUID` (RFC 4122 Big-Endian `BLOB(16)` UUID Storage):**
   - *Design Choice:* Within this deployable's SQLite schema, all `[GuidId]` primary and foreign keys are stored as 16-byte big-endian `BLOB` columns (`Guid.ToByteArray(bigEndian: true)`), cutting index footprint in half compared to text UUIDs while preserving lexicographical B-Tree sort order for sequential UUIDv7 keys (per the `DEC-BIFURCATED-UUID` generator decision). The dedicated-relay provider instead maps `Guid` to the native PostgreSQL `uuid` type.
   - *Rejected Alternative:* 36-char `TEXT` UUIDs (more than double the index footprint with slower collation) or little-endian `Guid.ToByteArray()` byte order (scatters sequential UUIDv7 keys across the B-Tree, destroying insert locality and range-scan ordering).
4. **`DEC-NO-DOUBLE-ENCRYPTION` (Holistic SQLCipher At-Rest Vault Protection):**
   - *Design Choice:* SQLCipher transparently encrypts all pages, tables, indices, and temporary files with AES-256 under the Stage 1 master key. Sensitive payloads, ratchet states, and cryptographic keys (e.g., `chat_attachments.encryption_key`) are intentionally stored as native `BLOB` columns directly inside SQLCipher without redundant column-level double-encryption (`AesGcmValueConverter`).
   - *Rejected Alternative:* Applying application-layer AES-GCM encryption on top of SQLCipher page encryption, which wastes CPU cycles and adds per-column nonce/tag overhead.
5. **`DEC-RELATIONAL-OVER-JSON` (Relational Schema Normalization over JSON Blobs):**
   - *Design Choice:* Domain aggregate components (mentions, attachments, link previews) are mapped to normalized relational tables and first-class columns rather than serialized JSON blobs, preserving referential integrity, database indexing, and efficient keyset CQRS queries.
   - *Rejected Alternative:* Storing structured domain collections in `*_json` text columns.
6. **`DEC-SQLITE-TICKS-UTC-DATETIME` (Integer Ticks over Provider DateTime Types):**
   - *Design Choice:* All `DateTimeOffset`/`DateTimeOffset?` properties convert through `DateTimeOffsetToTicksConverter` into `INTEGER` UTC tick columns, giving deterministic ordering and round-trip fidelity on an engine whose `datetime` handling is culture-ambiguous text.
   - *Rejected Alternative:* ISO-8601 text columns (lexicographic ordering breaks across offset representations) or native affinity types (SQLite has no true datetime storage class). The dedicated-relay provider uses native `timestamptz` instead.
