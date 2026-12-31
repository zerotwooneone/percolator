# Card A — Application & Hosting Engine (`Percolator.Application*`)

- `INV-PAYLOAD-OPACITY` — plugin payloads are opaque `AppId`-tagged bytes.
- `INV-CQRS-SEPARATION` — writes via aggregates/repos; reads via flat query services.
- `INV-CHANNEL-SERIALIZATION-GATE` — per-channel async lock around ratchet pipelines; unrelated channels proceed in parallel.
- `INV-PLAINTEXT-ZEROIZATION` — zeroize plaintext/key buffers immediately; logs carry sanitized metadata only.
- `INV-APP-EVENT-BUS-DECOUPLING` — `IApplicationEvent` ≠ `IDomainEvent`; async `ValueTask` dispatch; subscription/fault registration returns deterministic `IDisposable`.
- `DEC-OUTBOX-FIRST` — persist before transmit, always.
- `DEC-PRECRYPTO-REPLAY-FILTER` — replay/rate checks before asymmetric crypto.
- `DEC-OUT-OF-BAND-FAULT-ISOLATION` — subscriber faults go out-of-band, never republished to the bus (`HAZ-BUS-RECURSIVE-EVENT-STORMS`).
- `DEC-GENESIS-BLOB-TENANCY` — genesis avatar upload precedes channel persistence; tenancy delegated to initiating owner with exactly one active mailbox binding.
- Lifecycle engine (`Application/Hosting`): ordered steps, reverse teardown, gating by step inclusion — never inside a step (`INV-RELAY-ORDERED-LIFECYCLE`).
