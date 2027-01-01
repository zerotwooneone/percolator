# Percolator.Relay

Standalone Linux relay/exchange host for the Percolator network — a
self-contained `net11.0` (linux-x64) binary that stores no personas, holds no
private key material at rest, and keeps operational state in PostgreSQL. The
same apphost doubles as the provisioning, migration, liveness, and moderation
CLI.

## Verbs

```
Percolator.Relay serve                            # default: boot the host
Percolator.Relay init --out <dir>                 # generate key material + print RELAYIDENTITYID
Percolator.Relay identity                         # print RELAYIDENTITYID from mounted public key
Percolator.Relay migrate                          # apply schema migrations, exit 0
Percolator.Relay healthcheck                      # TCP-probe the transport listener
Percolator.Relay admin registrations list
Percolator.Relay admin registrations approve|reject|block <applicant-id>
```

## Deploy

```bash
cd source/Percolator.Relay
cp .env.example .env                  # fill in your Postgres settings
docker compose run --rm -v percolatorrelay_relay-secrets:/secrets-out \
    relay init --out /secrets-out
docker compose up -d
```

Dev stack (local build + Postgres + staged secrets):

```bash
cd source/Percolator.Relay

# One-time secret staging — idempotent, skip if Deploy/secrets/ exists.
# `init` must run first: it refuses a dir already holding relay secret
# files, while dev-secrets.sh tops up around them.
dotnet run --project . -- init --out "$PWD/Deploy/secrets"
bash Deploy/dev-secrets.sh

# Every session (`--build` only needed after source changes):
docker compose -f docker-compose.yml -f docker-compose.dev.yml up --build
```

> **Run `up` only after staging.** `Deploy/secrets/` and
> `Deploy/postgres/tls/` are bind-mount sources — if `compose up` runs
> while they're missing, Docker auto-creates them **root-owned**, and the
> staging commands then fail with `Permission denied`. Recover with
> `sudo chown -R "$USER:$USER" Deploy/secrets Deploy/postgres/tls` (or
> `sudo rm -rf` both and re-stage; regenerating rotates the relay's
> signing identity).
>
> `dev-secrets.sh` cannot produce `relay_server_secret_params` (a libsignal
> zkgroup blob) — see the comment inside the script / Deploy/README.md §
> "Secret provisioning" for the generation snippet. The relay fails closed
> at startup (`SECRET_FILE_UNREADABLE`) until the file exists.

Full runbook — secret provisioning, split-role migrations, multi-relay
cohabitation, Postgres hygiene, troubleshooting:
[Deploy/README.md](Deploy/README.md).

## Develop

Requires the .NET 11 SDK (`net11.0`). Build/test **per project only** — the
full solution contains Windows-only projects that do not build on Linux.

```bash
dotnet build source/Percolator.Relay/Percolator.Relay.csproj
dotnet test  source/Percolator.Relay.Tests/Percolator.Relay.Tests.csproj
dotnet test  source/Percolator.Application.Tests/Percolator.Application.Tests.csproj
```

Known pre-existing Linux-environment failures in
`Percolator.Infrastructure.Tests` (Windows-path assertions, one Tofu test) are
not relay regressions.

## Architecture

- `Domain/` — value objects (`MountedFilePath`, `WritableDirectoryPath`,
  `ServeBindEndpoint`), the closed `CliVerb` set, host error codes
- `Adapters/` — `Cli/` (parser, renderer, exit-code mapper), `Environment/`
  (env binders, `SecretFileReader`, `IEnvVarSource`), `Secrets/`
  (`RelaySecretGenerator`)
- `Composition/` — per-verb composition roots: `ServeComposition`,
  `AdminComposition`, `MigrateComposition`
- `Program.cs` — thin verb dispatcher

Design contract: [Design.md](Design.md) (`DEP-RELAY-HOST`). Implementation
plan: `linux-relay.md` (§5.4 compose/§3.6 posture references throughout).
