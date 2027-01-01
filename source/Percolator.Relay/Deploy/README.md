# Percolator.Relay — Deployment Runbook

Standalone Linux relay/exchange host (`net11.0`, linux-x64, self-contained).
Stores no personas, holds zero private key material at rest; operational state
lives in PostgreSQL. Root secrets arrive only as deployment-mounted files.

Artifacts in this tree:

| Path | Purpose |
| :--- | :--- |
| `Percolator.Relay/Dockerfile` | Multi-stage image: `sdk:11.0` build → `runtime-deps:11.0` (glibc — required by the vendored `libsignal_shim.so`); non-root `app` user; digest-pinned bases; `STOPSIGNAL SIGTERM` + `HEALTHCHECK` via the `healthcheck` verb |
| `Percolator.Relay/.dockerignore` + `Dockerfile.dockerignore` | Build-context exclusions (`bin/`/`obj/`/tests/docs/secrets). `Dockerfile.dockerignore` is the file BuildKit actually loads for a non-root Dockerfile — keep the two in sync |
| `Percolator.Relay/docker-compose.yml` | **Prod shape:** relay-only service driven by `.env`, external Postgres, named-volume secrets, hardened posture |
| `Percolator.Relay/docker-compose.dev.yml` | **Dev overlay:** adds `build:`, TLS-enabled `postgres:17`, and `secrets-init` staging — merge with the base file for a one-command local stack |
| `Percolator.Relay/.env.example` | Production env template — `cp .env.example .env` and fill in |
| `Deploy/dev.env` | Dev container env loaded by the overlay |
| `Deploy/dev-secrets.sh` | DEV-ONLY secret generation (`Deploy/secrets/`) — or use `init` (§2) |
| `Deploy/postgres/generate-dev-tls.sh` | DEV-ONLY self-signed Postgres TLS assets (`Deploy/postgres/tls/`) |

---

## 1. CLI verbs

`/app/Percolator.Relay` (the image entrypoint) takes one leading verb:

| Verb | Purpose |
| :--- | :--- |
| `serve` (default) | Boot the full relay host — env bind → compose → migrations → listeners |
| `init --out <dir>` | Generate the Ed25519 signing keypair + zkgroup `ServerSecretParams` as mode-`0400` files; prints the derived `RELAYIDENTITYID`. Refuses to overwrite existing files |
| `identity` | Derive and print `RELAYIDENTITYID` from the mounted **public** key (`SECRETS__SIGNINGPUBLICKEYFILE`) |
| `migrate` | Apply pending schema migrations then exit `0` — the split-role DDL one-shot (Compose `service_completed_successfully`, k8s `initContainer`) |
| `healthcheck` | TCP-connect `127.0.0.1:$TRANSPORT__PORT` (default 5100); exit `0` when accepting. Backs the image `HEALTHCHECK` — no procps needed |
| `admin registrations list` | List pending registration applicants |
| `admin registrations approve\|reject\|block <id>` | Latch a moderation decision in Postgres |

`init`/`identity` let a fresh host bootstrap with **Docker alone** — no .NET
SDK on the operator's machine.

## 2. Secrets & key material

Secrets are files at `0400` (or `0600`) — `SecretFileReader` fails closed when
a file is group- or world-readable (`mode & 0o077 != 0`), checked on the open
file handle. Zero secrets via env vars or argv: the Postgres password is read
only from `POSTGRES__PASSWORDFILE`; an inline `PASSWORD` is rejected.

**Provision via the image (recommended):**

```bash
# Into the compose-managed secrets volume (project name prefixes the volume).
# /secrets-out is an app-owned mountpoint in the image — a fresh named volume
# inherits its ownership, so the non-root binary can write:
docker compose -f source/Percolator.Relay/docker-compose.yml \
  run --rm -v <project>_relay-secrets:/secrets-out \
  relay init --out /secrets-out
# prints: RELAYIDENTITYID=<guid> — record it for pinning / admin

# Or into a host dir — the dir must be writable by uid 1654 (the app user):
mkdir -p secrets && chown 1654:1654 secrets
docker run --rm -v "$PWD/secrets:/secrets-out" \
  percolator-relay:dev init --out /secrets-out
```

Generated files:

| File | Mounted as | Contents |
| :--- | :--- | :--- |
| `relay_signing_private_key` | `/run/secrets/relay_signing_private_key` | Raw 32-byte Ed25519 seed |
| `relay_signing_public_key` | `/run/secrets/relay_signing_public_key` | Raw 32-byte Ed25519 pubkey |
| `relay_server_secret_params` | `/run/secrets/relay_server_secret_params` | zkgroup `ServerSecretParams` blob |
| `postgres_password` | `/run/secrets/postgres_password` | (operator-provided DB credential — `init` does not generate this) |

**Dev stack:** `Deploy/secrets/` needs all four files, and no single tool
writes them all — `init` produces the libsignal key material but not
`postgres_password`; `dev-secrets.sh` produces `postgres_password` + the
Postgres TLS assets but **cannot** produce `relay_server_secret_params`
(openssl can't make a zkgroup blob). Run both, `init` first — it refuses a
directory that already contains relay secret files, while `dev-secrets.sh`
skips existing files:

```bash
cd source/Percolator.Relay
dotnet run --project . -- init --out "$PWD/Deploy/secrets"
bash Deploy/dev-secrets.sh
```

`secrets-init` then stages everything into the named volumes at `compose up`.

`Deploy/secrets/` and `Deploy/postgres/tls/` are excluded from the build
context and git-ignored; do **not** commit their contents.

The `RELAYIDENTITYID` pin makes a key-file mixup a hard startup failure —
paste the value `init`/`identity` printed. Left unset, `serve` accepts the
derived identity (TOFU) and `admin` derives it from the mounted public key.

## 3. Dev stack

`Deploy/secrets/` + `Deploy/postgres/tls/` must exist **before** `up` —
`secrets-init` bind-mounts them (a missing source is auto-created by the
daemon as a root-owned empty dir, which then also breaks host-side writes).
One-time staging (§2) — both steps are idempotent and skip existing files;
re-run only after deleting `Deploy/secrets/` (fresh clone, dev-identity
rotation). `compose down -v` does **not** require re-staging: `secrets-init`
re-copies from the host files on the next `up`.

```bash
cd source/Percolator.Relay

# once per secrets dir:
dotnet run --project . -- init --out "$PWD/Deploy/secrets"
bash Deploy/dev-secrets.sh

# every session (`--build` only needed after source changes):
docker compose -f docker-compose.yml -f docker-compose.dev.yml up --build
```

- `postgres:17` runs `ssl=on` against the self-signed cert so
  `SslMode.Require` is exercised end-to-end — `SslMode.Disable` is never used.
- `secrets-init` is a run-once staging container: plain `docker compose`
  ignores `uid`/`gid`/`mode` on `secrets:` mounts (swarm-only), so it copies
  `Deploy/secrets/*` + `Deploy/postgres/tls/*` into named volumes at the
  ownership/mode each consumer requires (`1654` `app` for the relay, `999`
  `postgres` for TLS keys — Postgres refuses group/world-readable keys).
- `127.0.0.1:${RELAY_POSTGRES_PORT:-5432}` is published for host-side dev
  (loopback plaintext is exempt from the link-TLS invariant). Remove for
  container-only dev.
- Relay posture (§3.6): non-root, read-only root fs, blob volume + `/tmp`
  tmpfs as the only writable mounts, `cap_drop: ALL`, `no-new-privileges`,
  `nofile: 65536`, `ulimits.core: 0`, `mem_limit = memswap_limit = 512m`
  (RAM-only state never pages), `DOTNET_GCHeapHardLimit` ≈ 75% of `mem_limit`.

Production deployments should reproduce this posture (or stricter); the base
compose file is the reference.

## 4. Production deploy

```bash
cd source/Percolator.Relay
cp .env.example .env          # fill in POSTGRES__HOST etc.
docker compose run --rm -v <project>_relay-secrets:/secrets-out \
    relay init --out /secrets-out
docker compose up -d          # postgres is external — no dev overlay
```

**Split-role migrations (recommended prod model):** run `migrate` once under a
DDL-capable role, then run `serve` with `MIGRATIONPOLICY=SkipMigrations` and a
DML-only role:

```bash
docker compose run --rm \
  -e PERCOLATOR_RELAY__POSTGRES__USERNAME=relay_migrator \
  relay migrate            # exits 0 when schema is current
```

In Kubernetes this maps to an `initContainer` running `migrate` before the
`serve` container starts.

## 5. `admin` verb

`admin` is a DB-only composition: no sockets, no migrations, no pruners, no
secret files beyond the mounted **public** key it uses to derive the identity.

```bash
# Inside the running container — RELAYIDENTITYID comes from the env file, or
# is derived from the mounted public key automatically:
docker exec <relay-container> /app/Percolator.Relay admin registrations list
docker exec <relay-container> /app/Percolator.Relay admin registrations approve <applicant-id>
# … same shape for `reject` and `block`.

# Or one-shot (compose supplies the env file):
docker compose -f source/Percolator.Relay/docker-compose.yml run --rm \
    relay admin registrations list
```

Decisions are latched in Postgres and re-read on each applicant attempt —
moderation takes effect without restarting `serve`.

## 6. Multi-relay cohabitation

One project name + one env file per instance:

```bash
cp .env.example relay-b.env
# edit relay-b.env:
#   RELAY_ENV_FILE=relay-b.env          # same file feeds container env + interpolation
#   RELAY_TRANSPORT_PORT=5200           # host-side publish (container stays 5100)
#   RELAY_STUN_PORT=3578                # host-side publish (container stays 3478)
#   RELAY_BIND_IP=10.0.0.7              # optional: pin to one NIC
#   PERCOLATOR_RELAY__POSTGRES__DATABASE=percolator_relay_b
#   distinct POSTGRES__USERNAME + password file per relay
docker compose -p relay-b --env-file relay-b.env \
  -f source/Percolator.Relay/docker-compose.yml up -d
docker compose -p relay-b run --rm -v relay-b_relay-secrets:/secrets-out \
  relay init --out /secrets-out       # each relay gets its OWN key material
```

Two supported Postgres topologies:

- **Isolated stacks** (default dev shape): each `-p` project runs its own
  Postgres container — nothing shared, no cross-relay trust assumptions.
- **Shared external Postgres**: omit the dev overlay; each relay env file
  points at the same host with a **distinct `DATABASE` + role** (and ideally
  a distinct password file). Relay identity isolation comes from the distinct
  keypairs — never reuse one relay's secrets across instances.

## 7. `PERCOLATOR_RELAY__*` reference

Complete env surface for `serve` (plan §5.4). All durations are **integer
seconds**; sizes are bytes unless noted.

| Variable | Required | Default / dev value | Purpose |
| :--- | :--- | :--- | :--- |
| `POSTGRES__HOST` | yes | `postgres` | DB host |
| `POSTGRES__PORT` | yes | `5432` | DB port |
| `POSTGRES__DATABASE` | yes | `percolator_relay` | DB name |
| `POSTGRES__USERNAME` | yes | `percolator_relay` | DB role |
| `POSTGRES__PASSWORDFILE` | yes | `/run/secrets/postgres_password` | Mounted password file (only credential channel) |
| `POSTGRES__SSLMODE` | yes | `Require` | Npgsql `SslMode`; `Disable` rejected off-loopback; production should use `VerifyFull` |
| `POSTGRES__MAXPOOLSIZE` | no | `20` | Pool ceiling (H-4; see PgBouncer note) |
| `POSTGRES__COMMANDTIMEOUT` | no | `30` | Command timeout, seconds |
| `POSTGRES__CONNECTTIMEOUT` | no | `15` | Connect timeout, seconds |
| `TRANSPORT__PORT` | yes | `5100` | gRPC TLS 1.3/HTTP-2 TCP listener — **container-internal, fixed**: under docker compose the publish mapping assumes 5100; remap the host side via `RELAY_TRANSPORT_PORT`, never this key |
| `TRANSPORT__BINDADDRESS` | yes | `0.0.0.0` | Bind address (`ServeBindEndpoint`) |
| `STUN__PORT` | yes | `3478` | UDP STUN binding responder — **container-internal, fixed**: remap the host side via `RELAY_STUN_PORT`, never this key |
| `SECRETS__SIGNINGPRIVATEKEYFILE` | yes | `/run/secrets/relay_signing_private_key` | Ed25519 signing private key |
| `SECRETS__SIGNINGPUBLICKEYFILE` | yes | `/run/secrets/relay_signing_public_key` | Ed25519 signing public key |
| `SECRETS__SERVERSECRETPARAMSFILE` | yes | `/run/secrets/relay_server_secret_params` | zkgroup `ServerSecretParams` |
| `RELAYIDENTITYID` | optional everywhere | unset | `PublicIdentityId` pin; `admin` derives it from the public key when unset |
| `BLOBROOT` | yes | `/var/lib/percolator-relay/blobs` | `LocalFileChunkStore` root (mounted volume) |
| `MIGRATIONPOLICY` | no | `ApplyMigrations` | `ApplyMigrations` \| `SkipMigrations` |
| `REGISTRATIONSTRATEGY` | no | `ApprovalRequired` | `ApprovalRequired` \| `Open` \| `Closed` |
| `POLICY__MAXMAILBOXES` | no | `1024` | `RelayHostingPolicy` ceiling |
| `POLICY__MAXMAILBOXBYTES` | no | `67108864` (64 MiB) | Per-mailbox byte ceiling |
| `POLICY__ENVELOPETTL` | no | `1209600` (14 d) | Queued-envelope TTL, seconds (physical prune) |
| `POLICY__MAXPENDINGREGISTRATIONS` | no | `1000` | Pending-approval backlog cap; new submissions get `ResourceExhausted` at limit |
| `POLICY__PENDINGREGISTRATIONTTL` | no | `604800` (7 d) | Unreviewed `PendingApproval` TTL, seconds; decided rows are never pruned |
| `RATELIMIT__MAXREQUESTSPERMINUTE` | no | `120` | `AuthenticatedMemberRateLimiterOptions` field |
| `RATELIMIT__WINDOW` | no | `60` | Rate-limit window, seconds |
| `BLOBS__MAXQUOTABYTES` | no | `5368709120` (5 GiB) | Blob-root quota (feeds `RelayBlobRetentionPruner`) |
| `BLOBS__TTL` | no | `604800` (7 d) | Blob retention TTL, seconds |
| `FEATURES` | no | `All` (dev) / `DefaultCore` (.env.example) | `RelayFeatureFlags` set or named members; STUN is a feature flag — no separate enable toggle |
| `LIMITS__MAXCONCURRENTCONNECTIONS` | no | `2048` | H-1 Kestrel bound |
| `LIMITS__MAXSTREAMSPERCONNECTION` | no | `256` | H-1 HTTP/2 bound |
| `LIMITS__INITIALCONNECTIONWINDOWSIZE` | no | `1048576` | H-1 HTTP/2 window |
| `LIMITS__INITIALSTREAMWINDOWSIZE` | no | `262144` | H-1 HTTP/2 window |
| `LIMITS__KEEPALIVEPINGDELAY` | no | `30` | H-1 HTTP/2 keepalive, seconds |
| `LIMITS__KEEPALIVEPINGTIMEOUT` | no | `20` | H-1 HTTP/2 keepalive, seconds |
| `LIMITS__MAXRECEIVEMESSAGESIZE` | no | `4194304` | gRPC max message size |
| `LIMITS__REQUESTHEADERSTIMEOUT` | no | `30` | H-1 Kestrel request-headers timeout, seconds |
| `LIMITS__KEEPALIVETIMEOUT` | no | `130` | H-1 Kestrel keep-alive timeout, seconds |
| `LIMITS__MAXREQUESTHEADERCOUNT` | no | `100` | H-1 Kestrel max request header count |
| `LIMITS__MAXREQUESTHEADERSTOTALSIZE` | no | `32768` | H-1 Kestrel max request headers total size, bytes |
| `LIMITS__TLSHANDSHAKETIMEOUT` | no | `10` | H-1 Kestrel TLS handshake timeout, seconds |
| `DOTNET_GCHeapHardLimit` | no | `0x18000000` | ≈75–80% of container memory limit (H-3) |

`POSTGRES__*` is the full group: `{HOST, PORT, DATABASE, USERNAME,
PASSWORDFILE, SSLMODE, MAXPOOLSIZE, COMMANDTIMEOUT, CONNECTTIMEOUT}`.
`TRANSPORT__*` = `{PORT, BINDADDRESS}`; `SECRETS__*` =
`{SIGNINGPUBLICKEYFILE, SIGNINGPRIVATEKEYFILE, SERVERSECRETPARAMSFILE}`;
root vars = `{RELAYIDENTITYID, BLOBROOT, MIGRATIONPOLICY,
REGISTRATIONSTRATEGY}`; `LIMITS__*` =
`{MAXCONCURRENTCONNECTIONS, MAXSTREAMSPERCONNECTION,
INITIALCONNECTIONWINDOWSIZE, INITIALSTREAMWINDOWSIZE, KEEPALIVEPINGDELAY,
KEEPALIVEPINGTIMEOUT, MAXRECEIVEMESSAGESIZE, REQUESTHEADERSTIMEOUT,
KEEPALIVETIMEOUT, MAXREQUESTHEADERCOUNT, MAXREQUESTHEADERSTOTALSIZE,
TLSHANDSHAKETIMEOUT}`; `POLICY__*` =
`{MAXMAILBOXES, MAXMAILBOXBYTES, ENVELOPETTL, MAXPENDINGREGISTRATIONS,
PENDINGREGISTRATIONTTL}`; `BLOBS__*` =
`{MAXQUOTABYTES, TTL}`.

**Verb env subsets:** `migrate` reads `POSTGRES__*` only; `identity` reads
`SECRETS__SIGNINGPUBLICKEYFILE` only; `healthcheck` reads `TRANSPORT__PORT`
only; `admin` reads `POSTGRES__*` + `RELAYIDENTITYID` (or derives the identity
from `SECRETS__SIGNINGPUBLICKEYFILE`).

**Not env-exposed (by design):** `AUTOAPPROVELOCALHOST` is pinned `false`
in code (§3.4 — never an env toggle on a standalone host);
`POSTGRES__ROOTCERTFILE` is deferred (P-2); an inline `POSTGRES__PASSWORD`
env is rejected.

## 8. Postgres hygiene (production)

- **Parameter logging:** keep `log_statement=none` and
  `log_min_duration_statement=-1` so routing tokens and identity pins never
  land in Postgres logs. (The dev compose sets these explicitly; production
  managed Postgres must be configured equivalently.)
- **Storage:** run Postgres on encrypted-at-rest storage; the schema is
  operational state only but ciphertext envelopes + routing metadata are
  still sensitive at rest.
- **Autovacuum:** tune `autovacuum` (e.g. lower
  `autovacuum_vacuum_scale_factor` / `autovacuum_vacuum_threshold` on
  envelope/token tables) so pruned rows are physically reclaimed promptly.
- **Link TLS:** dev uses `SslMode.Require` against the self-signed cert.
  Production against external/managed Postgres should use
  `SslMode.VerifyFull` — encrypted *and* hostname-verified. `VerifyFull`
  verifies against the system CA bundle today; a mounted `RootCertificate`
  file option for private-CA deployments (`POSTGRES__ROOTCERTFILE`) is a
  tracked prerequisite (P-2) — not yet implemented.
- **Pooling (H-4):** `POSTGRES__MAXPOOLSIZE` (default 20) is the in-process
  lever; for larger deployments front Postgres with PgBouncer in
  transaction-pooling mode.
- **Least-privilege migrations:** see §4 — `migrate` under DDL role, `serve`
  under DML-only role with `SkipMigrations`.
- **Edge boundary (H-1):** for production, an L4/L7 edge proxy (Envoy/
  HAProxy) in front of the transport port is the recommended public boundary
  (TLS passthrough — the relay terminates its own ephemeral TLS 1.3), adding
  connection-rate limiting and slowloris defense ahead of the H-1 in-process
  bounds.

## 9. Troubleshooting

| Symptom | Likely cause |
| :--- | :--- |
| Relay exits `SecretLoadError` (4) | Missing/mode-too-open file under `/run/secrets/` — `mode & 0o077 != 0` is rejected |
| Relay exits `ConfigurationError` (3) | Malformed `PERCOLATOR_RELAY__*` value — binding is fail-closed before sockets bind |
| Relay exits `DatabaseUnreachable` (5) | Postgres not healthy / `SslMode.Require` vs `ssl=off`, or wrong `PASSWORDFILE` contents |
| Relay exits `Cancelled` (7) | SIGINT/SIGTERM arrived mid-operation — normal on `docker stop` |
| `admin` fails before touching the DB | Neither `RELAYIDENTITYID` nor `SECRETS__SIGNINGPUBLICKEYFILE` resolvable |
| `init` refuses to write | Output dir already contains relay secret files — remove them explicitly |
| `healthcheck` exits `Unhealthy` (8) | Transport listener not accepting on `127.0.0.1:$TRANSPORT__PORT` |
| `compose up` fails reading secrets | `init`/`dev-secrets.sh` not run, or staging (`secrets-init`) failed |
| Relay exits `DatabaseUnreachable` with DNS errors in dev | A `.env` copied from `.env.example` hijacks `RELAY_ENV_FILE` interpolation (it self-references `.env`) — remove it or run with `--env-file Deploy/dev.env` |
