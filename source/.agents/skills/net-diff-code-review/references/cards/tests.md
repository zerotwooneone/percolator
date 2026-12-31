# Card T — Test Code & Harness (`*.Tests`, `ApplicationIntegrationTests`)

- `unit-testing.md`: deterministic (no real clock/network/fs in unit tests — `FakeTimeProvider`), fakes over deep mocks, AAA, black-box asserts, parameterized tests, test-data factories.
- `[VM-010]` — state-based asserts, never `Received(N)`/`Verify()`.
- `[VM-011]` — no brittle property-setter/`Task.Delay`/`HaveCount(N)` tests.
- `[VM-012]` — in-memory runner unless real dispatcher is required.
- Rule 15 — signal-await, no `Task.Delay` (except bounded physical-event waits in real-socket integration tests).
- Rule 13/14 — harness may *inspect* but must not *mutate* node/relay state via DI; no coordinator backdoor dictionaries.
- `DEC-PG-CONTRACT-PARITY-VERIFICATION` — contract-parity test suites shared across Sqlite and Postgres providers.
