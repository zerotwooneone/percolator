# SQLCipher (`SQLitePCLRaw.bundle_e_sqlcipher`) SOUP Specification

Spec: [soup-spec](../spec/soup-spec.md)

## 1. Component Identification and Provenance

| Property | Value |
| :--- | :--- |
| **Component Name** | `SQLitePCLRaw.bundle_e_sqlcipher` (Managed binding + native `e_sqlcipher` SQLite/SQLCipher engine) |
| **Supplier / Maintainer** | Eric Sink (`SQLitePCL.raw`, NuGet) packaging Zetetic LLC SQLCipher + SQLite |
| **Safety Classification & Rationale** | **Class C** (IEC 62304 Clause 4.3).<br/>*Rationale:* Provides full-database AES-256-CBC + HMAC-SHA512 authenticated at-rest encryption for local persona vaults (`SYS-AT-REST-VAULT-ENCRYPTION`). Failure to encrypt pages, silent fallback to plaintext SQLite, or key-derivation corruption directly exposes stored private identity keys, ratchet states, and message histories on unattended storage (`HAZ-OFFLINE-DISK-EXTRACTION`). |
| **Approved Version** | NuGet `SQLitePCLRaw.bundle_e_sqlcipher` `2.1.10` (referenced in `Percolator.Infrastructure.Sqlite.csproj`) |
| **License Model** | Apache-2.0 (`SQLitePCL.raw`) / BSD-style (SQLCipher Community Edition) |
| **Delivery & Linking Format** | NuGet package bundling managed wrapper and native `e_sqlcipher` shared libraries per RID (`win-x64`, `linux-x64`) |
| **Upstream Repository URL** | `https://github.com/ericsink/SQLitePCL.raw` / `https://github.com/sqlcipher/sqlcipher` |

## 2. Hardware and Software Prerequisites

- **Supported Operating Systems & Runtimes:** Windows 10/11 64-bit (`win-x64`) and Linux 64-bit (`linux-x64`, glibc 2.35+); Microsoft .NET 10.0 Runtime.
- **Native Prerequisites:** Native `e_sqlcipher` library resolved via `SQLitePCL.Batteries_V2.Init()` prior to opening any `SqliteConnection`.

## 3. Specified Functional and Performance Capabilities

### 3.1 Active Functional & Capacity Envelope

1. **`SOUP-SQLCIPHER-AT-REST-ENCRYPTION` (Page-Level Authenticated Database Encryption):** [Verify: Integration]
   Encrypts and authenticates all SQLite database pages and WAL/journal files at rest using AES-256-CBC with per-page HMAC-SHA512 authentication keyed via the native C-API `sqlite3_key` using the SQLCipher 4 raw-key form `x'<64-hex>'` supplied by the local vault unlock workflow — never via `PRAGMA key` SQL statement text.
   - *Capacity & Concurrency Constraints:* Database connections are created per operation via `IDbContextFactory<PercolatorDbContext>` in WAL mode with bounded busy timeouts.
   - *Architectural Quarantine Adapter:* `Percolator.Infrastructure.Sqlite` (`PercolatorDbContext`, `SqlCipherPragmaInterceptor`, `SqlCipherDatabaseUnlockCoordinator`).

### 3.2 Unused and Prohibited Capabilities (FDA OTS Guidance §V.A.2)

1. **Unencrypted Plaintext SQLite Fallback:**
   - *Prohibited Behavior:* Opening any persona vault database without applying a non-empty key via `sqlite3_key` or falling back to standard `e_sqlite3` when `e_sqlcipher` is unavailable.
   - *Quarantine Enforcement:* `Percolator.Infrastructure.Sqlite` initializes `SQLitePCLRaw.bundle_e_sqlcipher` exclusively and verifies cipher activation before executing schema or data queries.

## 4. Known Anomalies and Cybersecurity Evaluation

1. **`SOUP-SQLCIPHER-ANO-WAL-RESIDUE` (Uncheckpointed WAL/SHM Sidecar Files):**
   - **External Reference / Defect:** SQLite WAL-mode sidecar file lifecycle.
   - **Supplier Summary:** In WAL mode, committed pages remain in `-wal` sidecar files until checkpointed; improper shutdown or unclosed pooled connections can leave file handles open across session lock.
   - **Safety & Security Impact:** Delayed handle release during vault lock or emergency wipe ([`HAZ-POST-LOCK-MEMORY-RESIDUE`](../RiskRegister.md#2-endpoint-availability-and-integrity-hazards)).
   - **Compensating Risk Control:** All WAL pages are encrypted identically to main database pages by SQLCipher, and session lock explicitly clears `SqliteConnection.ClearAllPools()` and disposes active contexts.
