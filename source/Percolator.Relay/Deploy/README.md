# Percolator.Relay — Deployment Runbook

Standalone Linux relay/exchange host (`net11.0`, linux-x64, self-contained).
Stores no personas, holds zero private key material at rest; operational state
lives in PostgreSQL. Root secrets arrive only as deployment-mounted files.

Artifacts in this tree:

| Path | Purpose |
| :--- | :--- |
| `Percolator.Relay/Dockerfile` | Multi-stage image: `sdk:11.0` build → `runtime-deps:11.0` (glibc — required by the vendored `libsignal_shim.so`); non-root `app` user; digest-pinned bases |
| `Percolator.Relay/.dockerignore` + `Dockerfile.dockerignore` | Build-context exclusions (`bin/`/`obj/`/tests/docs/secrets). `Dockerfile.dockerignore` is the file BuildKit actually loads for a non-root Dockerfile — keep the two in sync |
| `Percolator.Relay/docker-compose.yml` | Dev stack: TLS-enabled `postgres:17` + `relay`, full `PERCOLATOR_RELAY__*` surface, secrets mounts, hardened container posture |
| `Deploy/dev-secrets.sh` | DEV-ONLY placeholder secret generation (`Deploy/secrets/`) |
| `Deploy/postgres/generate-dev-tls.sh` | DEV-ONLY self-signed Postgres TLS assets (`Deploy/postgres/tls/`) |

---

## 1. Build the image

```bash
# 1) Pin base-image digests in Dockerfile (mandatory — the sha256 placeholders
#    are intentionally unresolvable until pinned):
docker buildx imagetools inspect mcr.microsoft.com/dotnet/sdk:11.0
docker buildx imagetools inspect mcr.microsoft.com/dotnet/runtime-deps:11.0
#    paste each "Digest:" value into the matching FROM line in the Dockerfile.

# 2) Build — context is source/, not the project dir:
docker build -f source/Percolator.Relay/Dockerfile -t percolator-relay:dev source/
```

The image runs as the non-root `app` user (uid 1654), publishes a
self-contained binary at `/app/Percolator.Relay`, and exposes exactly two
sockets — the gRPC transport TCP port (default 5100) and the STUN UDP port
(default 3478). There is no HTTP/admin/metrics listener by design.

## 2. Dev secrets (placeholders — never production)

```bash
bash source/Percolator.Relay/Deploy/dev-secrets.sh
```

Generates under `source/Percolator.Relay/Deploy/`:

| File | Mounted as | Contents |
| :--- | :--- | :--- |
| `secrets/postgres_password` | `/run/secrets/postgres_password` | Random hex password |
| `secrets/relay_signing_private_key` | `/run/secrets/relay_signing_private_key` | Raw 32-byte Ed25519 seed |
| `secrets/relay_signing_public_key` | `/run/secrets/relay_signing_public_key` | Raw 32-byte Ed25519 pubkey |
| `secrets/relay_server_secret_params` | `/run/secrets/relay_server_secret_params` | zkgroup `ServerSecretParams` blob |
| `postgres/tls/server.crt` / `server.key` | `/run/secrets/pg_tls_cert` / `pg_tls_key` | Self-signed Postgres TLS pair |

`relay_server_secret_params` **cannot** be produced by openssl — it must
deserialize via libsignal. Generate it with the vendored engine:

```bash
cd /tmp && dotnet new console -n mkrelayparams && cd mkrelayparams
dotnet add reference <repo>/source/Percolator.Infrastructure/Percolator.Infrastructure.csproj
cat > Program.cs <<'CS'
using Percolator.Infrastructure.Security;
File.WriteAllBytes(args[0],
    new ZkgroupCryptographyService().GenerateServerSecretParams().Span.ToArray());
CS
dotnet run -- <repo>/source/Percolator.Relay/Deploy/secrets/relay_server_secret_params
```

Until that file exists, `serve` fails closed at startup
(`SECRET_FILE_UNREADABLE`) — by design.

`Deploy/secrets/` and `Deploy/postgres/tls/` are excluded from the build
context by the dockerignore files; do **not** commit their contents.

## 3. Dev stack

```bash
docker compose -f source/Percolator.Relay/docker-compose.yml up --build
```

- `postgres:17` starts with `ssl=on` against the self-signed cert so the
  relay's `SslMode.Require` path is exercised end-to-end — `SslMode.Disable`
  is never used (`INV-PG-ENCRYPTED-DB-LINK`).
- `127.0.0.1:5432` is published so the relay binary can also run directly on
  the host during dev (`AllowInsecureLoopback` applies to loopback only).
  Remove that `ports:` block for container-only dev.
- Relay container posture (§3.6): non-root, read-only root fs, blob volume +
  `/tmp` tmpfs as the only writable mounts, `cap_drop: ALL`,
  `no-new-privileges`, `nofile: 65536`, `ulimits.core: 0` (`ulimit -c 0`),
  `mem_limit: 512m` + `memswap_limit: 512m` (no swap — RAM-only state must
  never page to disk), `DOTNET_GCHeapHardLimit` ≈ 75% of `mem_limit`.

Production deployments should reproduce this posture (or stricter) in their
orchestrator; the compose file is the reference implementation.

## 4. Operator `admin` verb

`admin` is a DB-only composition: no sockets, no migrations, no pruners, no
secret files. It needs only `PERCOLATOR_RELAY__POSTGRES__*` +
`PERCOLATOR_RELAY__RELAYIDENTITYID`.

```bash
# Inside the running serve container (env already present; set the identity):
docker exec -e PERCOLATOR_RELAY__RELAYIDENTITYID=<identity> \
    <relay-container> /app/Percolator.Relay admin registrations list

docker exec -e PERCOLATOR_RELAY__RELAYIDENTITYID=<identity> \
    <relay-container> /app/Percolator.Relay admin registrations approve <applicant-id>
# … same shape for `reject` and `block`.

# Or as a one-shot container (no published ports; secrets still mounted):
docker compose -f source/Percolator.Relay/docker-compose.yml run --rm \
    -e PERCOLATOR_RELAY__RELAYIDENTITYID=<identity> \
    relay admin registrations list
```

Decisions are latched in Postgres (D-2) and re-read on each applicant
attempt, so moderation via `admin` takes effect without restarting `serve`.

## 5. Secret provisioning (production)

- Mount secrets read-only at mode `0400` (preferred; `0600` acceptable) —
  `SecretFileReader` fails closed on Linux when a secret file is group- or
  world-readable (`mode & 0o077 != 0`). Docker `secrets:` mounts satisfy this
  when `uid`/`gid`/`mode` are set as in the compose file (the `app` uid is
  1654 — keep it in sync if the base image's `APP_UID` ever changes).
- **Zero secrets via env vars or argv.** The Postgres password is loaded only
  from `PERCOLATOR_RELAY__POSTGRES__PASSWORDFILE`; an inline `PASSWORD` env is
  rejected. `RELAYIDENTITYID` is a public identity pin, not secret material.
- The `ExpectedRelayIdentityId` pin (`RELAYIDENTITYID`) makes a key-file mixup
  a hard startup failure; derive the expected value before first deploy or
  leave unset to accept the derived identity (TOFU).

## 6. `PERCOLATOR_RELAY__*` reference

Complete env surface for `serve` (plan §5.4). TimeSpan-valued fields take
.NET `TimeSpan` strings (`d.hh:mm:ss`); sizes are bytes unless noted.

| Variable | Required | Default / dev value | Purpose |
| :--- | :--- | :--- | :--- |
| `POSTGRES__HOST` | yes | `postgres` | DB host |
| `POSTGRES__PORT` | yes | `5432` | DB port |
| `POSTGRES__DATABASE` | yes | `percolator_relay` | DB name |
| `POSTGRES__USERNAME` | yes | `percolator_relay` | DB role |
| `POSTGRES__PASSWORDFILE` | yes | `/run/secrets/postgres_password` | Mounted password file (only credential channel) |
| `POSTGRES__SSLMODE` | yes | `Require` | Npgsql `SslMode`; `Disable` rejected off-loopback; production should use `VerifyFull` |
| `POSTGRES__MAXPOOLSIZE` | no | `20` | Pool ceiling (H-4; see PgBouncer note) |
| `POSTGRES__COMMANDTIMEOUT` | no | `00:00:30` | Command timeout |
| `POSTGRES__CONNECTTIMEOUT` | no | `00:00:15` | Connect timeout |
| `TRANSPORT__PORT` | yes | `5100` | gRPC TLS 1.3/HTTP-2 TCP listener |
| `TRANSPORT__BINDADDRESS` | yes | `0.0.0.0` | Bind address (`ServeBindEndpoint`) |
| `STUN__PORT` | yes | `3478` | UDP STUN binding responder |
| `SECRETS__SIGNINGPRIVATEKEYFILE` | yes | `/run/secrets/relay_signing_private_key` | Ed25519 signing private key |
| `SECRETS__SIGNINGPUBLICKEYFILE` | yes | `/run/secrets/relay_signing_public_key` | Ed25519 signing public key |
| `SECRETS__SERVERSECRETPARAMSFILE` | yes | `/run/secrets/relay_server_secret_params` | zkgroup `ServerSecretParams` |
| `RELAYIDENTITYID` | serve: optional pin; admin: required | unset | `PublicIdentityId` pin / admin target identity |
| `BLOBROOT` | yes | `/var/lib/percolator-relay/blobs` | `LocalFileChunkStore` root (mounted volume) |
| `MIGRATIONPOLICY` | no | `ApplyMigrations` | `ApplyMigrations` \| `SkipMigrations` |
| `REGISTRATIONSTRATEGY` | no | `ApprovalRequired` | `ApprovalRequired` \| `Open` \| `Closed` |
| `POLICY__MAXMAILBOXES` | no | `1024` | `RelayHostingPolicy` ceiling |
| `POLICY__MAXMAILBOXBYTES` | no | `67108864` (64 MiB) | Per-mailbox byte ceiling |
| `POLICY__ENVELOPETTL` | no | `14.00:00:00` (14 d) | Queued-envelope TTL (physical prune) |
| `RATELIMIT__MAXREQUESTSPERMINUTE` | no | `120` | `AuthenticatedMemberRateLimiterOptions` field |
| `RATELIMIT__WINDOW` | no | `00:01:00` | Rate-limit window |
| `BLOBS__MAXQUOTABYTES` | no | `5368709120` (5 GiB) | Blob-root quota (feeds `RelayBlobRetentionPruner`) |
| `BLOBS__TTL` | no | `7.00:00:00` | Blob retention TTL |
| `FEATURES` | no | `All` | `RelayFeatureFlags`; STUN is a feature flag — no separate enable toggle |
| `LIMITS__MAXCONCURRENTCONNECTIONS` | no | `2048` | H-1 Kestrel bound |
| `LIMITS__MAXSTREAMSPERCONNECTION` | no | `256` | H-1 HTTP/2 bound |
| `LIMITS__INITIALCONNECTIONWINDOWSIZE` | no | `1048576` | H-1 HTTP/2 window |
| `LIMITS__INITIALSTREAMWINDOWSIZE` | no | `262144` | H-1 HTTP/2 window |
| `LIMITS__KEEPALIVEPINGDELAY` | no | `00:00:30` | H-1 HTTP/2 keepalive |
| `LIMITS__KEEPALIVEPINGTIMEOUT` | no | `00:00:20` | H-1 HTTP/2 keepalive |
| `LIMITS__MAXRECEIVEMESSAGESIZE` | no | `4194304` | gRPC max message size |
| `DOTNET_GCHeapHardLimit` | no | `0x18000000` | ≈75–80% of container memory limit (H-3) |

`POSTGRES__*` is the full group: `{HOST, PORT, DATABASE, USERNAME,
PASSWORDFILE, SSLMODE, MAXPOOLSIZE, COMMANDTIMEOUT, CONNECTTIMEOUT}`.
`TRANSPORT__*` = `{PORT, BINDADDRESS}`; `SECRETS__*` =
`{SIGNINGPUBLICKEYFILE, SIGNINGPRIVATEKEYFILE, SERVERSECRETPARAMSFILE}`;
root vars = `{RELAYIDENTITYID, BLOBROOT, MIGRATIONPOLICY,
REGISTRATIONSTRATEGY}`; `LIMITS__*` =
`{MAXCONCURRENTCONNECTIONS, MAXSTREAMSPERCONNECTION,
INITIALCONNECTIONWINDOWSIZE, INITIALSTREAMWINDOWSIZE, KEEPALIVEPINGDELAY,
KEEPALIVEPINGTIMEOUT, MAXRECEIVEMESSAGESIZE}`; `POLICY__*` =
`{MAXMAILBOXES, MAXMAILBOXBYTES, ENVELOPETTL}`; `BLOBS__*` =
`{MAXQUOTABYTES, TTL}`.

**Admin verb subset:** `PERCOLATOR_RELAY__POSTGRES__*` +
`PERCOLATOR_RELAY__RELAYIDENTITYID` only — no secrets/STUN/blob vars.

**Not env-exposed (by design):** `AUTOAPPROVELOCALHOST` is pinned `false`
in code (§3.4 — never an env toggle on a standalone host);
`POSTGRES__ROOTCERTFILE` is deferred (P-2); an inline `POSTGRES__PASSWORD`
env is rejected.

## 7. Postgres hygiene (production)

- **Parameter logging:** keep `log_statement=none` and
  `log_min_duration_statement=-1` so routing tokens and identity pins never
  land in Postgres logs. (The dev compose sets these explicitly; production
  managed Postgres must be configured equivalently.)
- **Storage:** run Postgres on encrypted-at-rest storage; the schema is
  operational state only (`INV-PG-OPERATIONAL-SCHEMA-ONLY`) but ciphertext
  envelopes + routing metadata are still sensitive at rest.
- **Autovacuum:** tune `autovacuum` (e.g. lower `autovacuum_vacuum_scale_factor`
  / `autovacuum_vacuum_threshold` on envelope/token tables) so pruned
  envelopes and tokens are physically reclaimed promptly rather than
  lingering as dead tuples.
- **Link TLS:** dev uses `SslMode.Require` against the self-signed cert.
  Production against external/managed Postgres should use
  `SslMode.VerifyFull` — encrypted *and* hostname-verified; `Require` alone
  is MITM-exposed on untrusted networks. `VerifyFull` verifies against the
  system CA bundle today; a mounted `RootCertificate` file option for
  self-signed/private-CA deployments (`POSTGRES__ROOTCERTFILE`) is a tracked
  prerequisite (P-2) — not yet implemented.
- **Pooling (H-4):** `POSTGRES__MAXPOOLSIZE` (default 20) is the in-process
  lever; for larger deployments front Postgres with PgBouncer in
  transaction-pooling mode.
- **Least-privilege migrations:** `MIGRATIONPOLICY=SkipMigrations` supports a
  split role model — a one-shot deploy step migrates under a DDL-capable
  role while the runtime role holds DML-only grants.
- **Edge boundary (H-1):** for production, an L4/L7 edge proxy (Envoy/
  HAProxy) in front of the transport port is the recommended public boundary
  (TLS passthrough — the relay terminates its own ephemeral TLS 1.3), adding
  connection-rate limiting and slowloris defense ahead of the H-1 in-process
  bounds.

## 8. Troubleshooting

| Symptom | Likely cause |
| :--- | :--- |
| `docker build` fails resolving base image | Placeholder sha256 digests not pinned — see §1 |
| Relay exits `SecretLoadError` (4) | Missing/mode-too-open file under `/run/secrets/` — check §5 perms (`mode & 0o077 != 0` is rejected) |
| Relay exits `ConfigurationError` (3) | Malformed `PERCOLATOR_RELAY__*` value — binding is fail-closed before sockets bind |
| Relay exits `DatabaseUnreachable` (5) | Postgres not healthy / `SslMode.Require` vs `ssl=off`, or wrong `PASSWORDFILE` contents |
| `admin` fails before touching the DB | `PERCOLATOR_RELAY__RELAYIDENTITYID` unset or malformed |
| `compose up` fails reading `Deploy/secrets/…` | `Deploy/dev-secrets.sh` not run (and params blob not generated — §2) |
