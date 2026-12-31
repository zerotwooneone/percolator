# Card R — Relay Host (`Percolator.Relay*`)

- `INV-RELAY-ENV-ONLY-CONFIG` — all config via `PERCOLATOR_RELAY__*` env; fail-closed on missing/malformed; no config files, no secret defaults.
- `INV-RELAY-SECRET-FILE-GATE` — secrets only as file paths; reject `mode & 0o077 != 0`; exact-length reads; zeroize buffers in `finally`; inline secret env rejected.
- `INV-RELAY-IDENTITY-UNDERKEYS` — identity re-derived from mounted pubkey; optional `RELAYIDENTITYID` pin must match; fail closed before transport binds.
- `INV-RELAY-ORDERED-LIFECYCLE` — fixed step order; reverse unwind; feature gating at step inclusion, never inside a step.
- `INV-RELAY-ADMIN-CONFINEMENT` — admin composes DB-only slice; zero secrets/transport/hosted services; private key never read on admin path.
- `INV-RELAY-COLDPATH-VERBS` — `init`/`identity`/`migrate`/`healthcheck` compose no listeners/hosted services; `init` writes `0400`, never overwrites.
- `INV-RELAY-PRIVACY-CLAMP` — `Warning` floor on framework + `Percolator.*` logs; identifiers (accounts, tokens, IPs, blob/queue/swarm IDs) prohibited in log templates.
- `INV-RELAY-PENDING-BOUND` — pending-registration cap (`MaxPendingRegistrations`, default 1000) + TTL pruner; `Approved`/`Rejected`/`Blocked` latched forever; `requested_at_utc` never refreshed.
- `DEC-RELAY-DISCRIMINATED-VERBS` — `CliVerb` discriminated family; decide/list unconfusable; exit-code mapping fixed.
- `DEC-RELAY-PERVERB-ROOTS` — `ServeComposition`/`AdminComposition`/`MigrateComposition` are the only `IServiceCollection` roots.
- `DEC-RELAY-INNER-WEBHOST-KESTREL` — transport limits apply only inside inner `WebApplication`; unset `TransportLimits` fields = option defaults.
- `DEC-RELAY-PERCOLATOR-PART-STAGING` — `.percolator-part` is the shared staging vocabulary between writer and orphan sweep.
- `DEC-RELAY-INMEMORY-ONLY-TELEMETRY` — `RelayOpsSnapshot` counters only from real `Interlocked` sources; no hot-table queries, no fake constant-zero telemetry.
- `DEC-RELAY-PINNED-IMAGE-DIGESTS` — sha256-pinned base images, self-contained `linux-x64`, non-root; secrets staged via `secrets-init` into named volumes.
- Register context: `SYS-BOUNDED-RELAY-QUOTAS`, `SYS-PRE-CRYPTO-INGRESS-PROTECTION` (two-tier: per-destination-account buckets + `HMAC(salt,IP)` blinded buckets — never raw IPs), `DEC-ACCOUNT-IDENTITY-RANDOM-ACI` (random ACI + first-claim `identity_key` pin + `existing_drain_token` re-claim), `HAZ-RELAY-IDENTITY-SQUAT`, `DEC-CANONICAL-PORT-RANGE` (5100–5199 only).
