# Seam Contracts (Stage 1.5 — Check Once After Slice Scans)

Check these sibling pairs for semantic drift. Drift between deliberate dual implementations
is where high-severity bugs hide.

1. **`TestRelayServer` ↔ `ServeComposition`:** The integration harness must compose the
   same lifecycle steps, adapters, and limits as production, or tests certify a fiction.
   Diff `TestRelayServer`'s service registration block against `ServeComposition`'s — any
   step/adapter/limit present in one and absent in the other needs justification.
2. **Sqlite ↔ Postgres provider parity:** Every new member on a shared repository port
   must exist in both providers with identical semantics and be exercised by the shared
   contract test suite (`DEC-PG-CONTRACT-PARITY-VERIFICATION`). Same for `InMemory*`
   fakes vs real adapters — a fake that skips real guard rails certifies nothing.
3. **Lifecycle engine ↔ host ordering:** `Percolator.Application.Hosting` step
   definitions vs `INV-RELAY-ORDERED-LIFECYCLE`'s fixed order — a step added in the
   engine but placed wrong in `ServeComposition` (or gated inside a step instead of at
   inclusion) is a finding.
4. **Migration ↔ entity parity:** Every new entity property under
   `Infrastructure.Sqlite`/`Postgres` persistence must appear in a migration of the same
   provider (`INV-PG-RELAY-SCHEMA-PARITY`); a mapped-but-unmigrated column fails at
   runtime, not compile time.
5. **Spec ↔ reality:** Register entries citing reviewed features (`RH-*`, `SYS-*`, `DEP-*`)
   must describe what `HEAD` actually does — an implemented-behavior/spec mismatch is an
   under- or over-spec finding.
