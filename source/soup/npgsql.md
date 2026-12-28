# Npgsql (`Npgsql` + `Npgsql.EntityFrameworkCore.PostgreSQL`) SOUP Specification

Spec: [soup-spec](../spec/soup-spec.md)

## 1. Component Identification and Provenance

| Property | Value |
| :--- | :--- |
| **Component Name** | `Npgsql` (managed ADO.NET PostgreSQL driver) + `Npgsql.EntityFrameworkCore.PostgreSQL` (EF Core provider mapping on top) |
| **Supplier / Maintainer** | Npgsql Development Team (`npgsql` GitHub organization; lead maintainer Shay Rojansky) |
| **Safety Classification & Rationale** | **Class B** (IEC 62304 Clause 4.3).<br/>*Rationale:* The driver mediates the dedicated relay's entire operational datapath — queued envelopes, mailbox capability rows, hosted pre-key public halves, and ledger state. Its failure modes yield recoverable disruption (connection faults, statement errors, availability loss, row corruption) rather than secret compromise: the schema it serves holds zero private key material and only blind ciphertext envelopes plus credential digests (`INV-PG-OPERATIONAL-SCHEMA-ONLY`), and transport confidentiality is enforced outside the component by fail-closed `SslMode` validation (`HAZ-INGRESS-RESOURCE-EXHAUSTION`, `HAZ-CRASH-STATE-DESYNC` are the bounding hazards). It is pure managed code — no unmanaged heap corruption surface — so it does not reach Class C key-material exposure even under fault. |
| **Approved Version** | NuGet `Npgsql.EntityFrameworkCore.PostgreSQL` `10.0.4` pinned in `Percolator.Infrastructure.Postgres.csproj`, resolving `Npgsql` `10.0.4` and EF Core `10.0.15` transitively |
| **License Model** | PostgreSQL License (permissive, MIT-equivalent) |
| **Delivery & Linking Format** | NuGet package; 100% managed .NET assemblies — zero native/shared-library prerequisites |
| **Upstream Repository URL** | `https://github.com/npgsql/npgsql` / `https://github.com/npgsql/efcore.pg` |

## 2. Hardware and Software Prerequisites

- **Supported Operating Systems & Runtimes:** Any OS supported by .NET 10.0 (Windows, Linux, macOS); the dedicated relay targets Linux containers (`linux-x64`).
- **Hardware Architecture:** Architecture-neutral managed IL; standard container memory budgets apply (connection pool bounded to `MaxPoolSize` per `PostgresRelayStorageOptions`).
- **Native / Unmanaged Prerequisites:** None — the driver is pure managed C#. TLS is supplied by the .NET `SslStream`/OS Schannel/OpenSSL stack of the host runtime, and the PostgreSQL server itself is external deployment infrastructure, not part of this product.

## 3. Specified Functional and Performance Capabilities

### 3.1 Active Functional & Capacity Envelope

1. **`SOUP-NPGSQL-RELAY-DATAPATH` (Async EF Core Relational Datapath for the Relay Schema):** [Verify: Integration]
   Provides LINQ-to-SQL translation, async query/command execution, change tracking, and connection pooling for the 13-table `PercolatorRelayDbContext` operational schema, including set-based `ExecuteDeleteAsync` batched pruning, `Contains`-translated `IN` predicates, and explicit transaction scopes for atomic pre-key dequeue and registration latching.
   - *Capacity & Concurrency Constraints:* One pooled `NpgsqlDataSource` per host (`MaxPoolSize` bounded, `CommandTimeout`/`ConnectTimeout` enforced); DbContexts are scoped per operation via `IDbContextFactory<PercolatorRelayDbContext>` — no ambient shared context across threads.
   - *Architectural Quarantine Adapter:* `Percolator.Infrastructure.Postgres` (`PercolatorRelayDbContext`, relay repositories, `PostgresRelayStorageOptions`).
2. **`SOUP-NPGSQL-TLS-TRANSPORT` (TLS-Protected Driver-to-Server Link):** [Verify: Integration]
   Provides TLS encryption of the relay↔database wire carrying operational data (queued ciphertext envelopes, routing tokens, capability credentials) with `SslMode.Require` as the minimum accepted mode.
   - *Capacity & Concurrency Constraints:* Certificate validation is delegated to the host OS TLS stack; loopback plaintext is permitted only under the explicit `AllowInsecureLoopback` escape hatch.
   - *Architectural Quarantine Adapter:* `Percolator.Infrastructure.Postgres` (`PostgresRelayStorageOptions.Validate` — rejects `SslMode.Disable` off-loopback before any connection string is built).

### 3.2 Unused and Prohibited Capabilities (FDA OTS Guidance §V.A.2)

1. **Plaintext `SslMode.Disable` Off-Loopback:**
   - *Prohibited Behavior:* Composing any `NpgsqlDataSource` or connection string with `SslMode.Disable` against a non-loopback host.
   - *Quarantine Enforcement:* `PostgresRelayStorageOptions.Validate()` throws at composition time (inside both `BuildConnectionString()` and `AddPercolatorRelayPostgresPersistence`) before any socket is opened.
2. **Vendor Extension Surface (Plugins, Replication, COPY, LISTEN/NOTIFY):**
   - *Prohibited Behavior:* `NpgsqlDataSourceBuilder` type plugins (NodaTime, NetTopologySuite, JSON mapping), logical/physical replication APIs, `COPY` bulk import/export streams, and `LISTEN`/`NOTIFY` channels — none are registered or invoked; the deployable opens connections exclusively through `UseNpgsql` with the validated connection string.
   - *Quarantine Enforcement:* No `NpgsqlConnection`/`NpgsqlDataSource` construction site exists outside `PostgresServiceCollectionExtensions` and the design-time `PercolatorRelayDbContextFactory`; EF Core maps only the declared relational surface.
3. **Concurrent Command Multiplexing on a Shared `NpgsqlConnection`:**
   - *Prohibited Behavior:* Issuing concurrent commands over one `NpgsqlConnection` — Npgsql permits only one command in flight per physical connection (no MARS equivalent), so concurrent use corrupts the protocol stream.
   - *Quarantine Enforcement:* Connections are never shared across operations — every repository call resolves its own `DbContext` from `IDbContextFactory<PercolatorRelayDbContext>` (one pooled connection per operation) and port methods expose `async`/`await` only.

## 4. Known Anomalies and Cybersecurity Evaluation

1. **`SOUP-NPGSQL-ANO-SQLSTATE-CONFLICT` (Vendor `SqlState` Conflict Codes Reachable in Normal Operation):**
   - **External Reference / Defect:** Driver/server behavior contract, not a defect — concurrent writers surface `PostgresException` with `SqlState` `23505` (unique violation) or `40001` (serialization failure).
   - **Supplier Summary:** PostgreSQL raises `23505` on constraint races (cross-instance insert-if-absent) and `40001` on S2PL serialization conflicts; `40001` raised at COMMIT escapes EF Core's `DbUpdateException` wrapping, while both codes reach EF callers as `DbUpdateException` with a `PostgresException` inner exception elsewhere.
   - **Relevance & Reachability:** Reachable by design — the stores intentionally ride these codes for atomic claim/upsert and lost-update detection on the capability and ledger hot paths.
   - **Safety & Security Impact:** Unhandled propagation would surface as a 500/terminal failure under concurrency (`HAZ-CRASH-STATE-DESYNC` adjacency); a `23505` mistaken for a fatal error could also wedge registration or mailbox creation.
   - **Compensating Risk Control:** All conflict sites catch `PostgresException`/`DbUpdateException` filtered on `SqlState` (`PostgresErrorCodes.UniqueViolation`, `SerializationFailure`) and retry with re-read — the vendor `SqlState` contract never crosses port boundaries.
2. **`CVE-2024-32655` (Protocol Message Size Overflow SQL Injection) — baseline-evaluated:**
   - **External Reference / Defect:** `CVE-2024-32655` / GHSA-x9vc-6hfv-hg8c (Npgsql `< 8.0.3` affected).
   - **Supplier Summary:** Crafted protocol message sizes could overflow and inject arbitrary SQL when `WriteNullableString`/`ReadSequential` paths handled attacker-influenced data.
   - **Relevance & Reachability:** Not reachable — the approved baseline (`10.0.4`) carries the upstream fix, and all queries flow through EF Core parameterized command generation rather than raw message construction.
   - **Safety & Security Impact:** Would enable SQL injection into relay tables (`HAZ-RELAY-HEADER-CORRELATION` adjacency) if it were reachable; evaluated and closed at baseline.
   - **Compensating Risk Control:** Pinned `10.0.4` baseline; EF Core parameterization throughout; `dotnet list package --vulnerable` CI monitoring per §5.
2. **`SOUP-NPGSQL-ANO-POOL-EXHAUSTION` (Connection Pool Starvation under Tenant Flood):**
   - **External Reference / Defect:** Driver behavior, not a defect — bounded `MaxPoolSize` queues excess concurrent requests rather than refusing them.
   - **Supplier Summary:** Under sustained concurrent load exceeding pool capacity, `NpgsqlConnection.OpenAsync` blocks until a slot frees or the connect timeout elapses.
   - **Relevance & Reachability:** Reachable — a dedicated multi-tenant relay under envelope-flood conditions can exhaust the pool, stalling mailbox capability checks for all tenants.
   - **Safety & Security Impact:** Availability degradation matching [`HAZ-INGRESS-RESOURCE-EXHAUSTION`](../RiskRegister.md#2-endpoint-availability-and-integrity-hazards); bounded rather than fatal because timeouts fail closed into `DomainResult` failures instead of hanging.
   - **Compensating Risk Control:** `MaxPoolSize`, `ConnectTimeout`, and `CommandTimeout` are validated non-zero at composition; capability-gated ingress quotas (`SYS-BOUNDED-RELAY-QUOTAS`) bound the concurrent work a flood can induce.

## 5. Maintenance and Obsolescence Plan

- **Vulnerability Monitoring Cadence:** Continuous automated scanning via `dotnet list package --vulnerable` in CI plus quarterly review of the Npgsql GitHub release/errata feed and NVD entries for `Npgsql` and `Npgsql.EntityFrameworkCore.PostgreSQL`.
- **Patch Qualification & Regression Verification:** Any version bump requires the full `Percolator.Infrastructure.Postgres.Tests` contract suite (Testcontainers round-trip), the shared `*ContractTests` Sqlite/Postgres parity cases, and a fresh `dotnet ef database update` + `\dt` table-inventory check on a scratch database before acceptance.
- **Obsolescence & Deprecation Contingency:** The relay ports are provider-agnostic — the SQLite provider already implements the identical contract surface — so abandonment migrates back to the Sqlite provider or to a thin ADO.NET replacement behind the same `PercolatorRelayDbContext` boundary without domain or application changes.
