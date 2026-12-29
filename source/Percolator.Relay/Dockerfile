# syntax=docker/dockerfile:1
# =============================================================================
# Percolator.Relay — standalone Linux relay/exchange host (net11.0, linux-x64).
#
# The build context is the source/ directory, NOT this folder:
#   docker build -f source/Percolator.Relay/Dockerfile -t percolator-relay:dev source/
#
# Base images MUST be pinned by digest — the image build supply chain is a
# trust boundary (plan §3.6). The digests below are PLACEHOLDERS: pin each to
# the current manifest digest at build time:
#   docker buildx imagetools inspect mcr.microsoft.com/dotnet/sdk:11.0
#   docker buildx imagetools inspect mcr.microsoft.com/dotnet/runtime-deps:11.0
#
# glibc base (Ubuntu) is REQUIRED — the vendored libsignal_shim.so is a glibc
# binary. Do NOT switch to musl/Alpine/chiseled images.
# =============================================================================

# -----------------------------------------------------------------------------
# build — full SDK, self-contained publish for linux-x64
# -----------------------------------------------------------------------------
# Pinned 2026-02-25 (regenerate via the header command when bumping).


FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
WORKDIR /src

# Restore layer: copy only the csproj graph so `dotnet restore` stays cached
# until a project file changes. This is the transitive ProjectReference
# closure of Percolator.Relay.csproj (plan §5.3). If the graph grows, add the
# new csproj here — restore fails loudly on a missing reference path.
COPY Percolator.Relay/Percolator.Relay.csproj                                     Percolator.Relay/
COPY Percolator.Domain.Kernel/Percolator.Domain.Kernel.csproj                     Percolator.Domain.Kernel/
COPY Percolator.Domain/Percolator.Domain.csproj                                   Percolator.Domain/
COPY Percolator.PluginSdk/Percolator.PluginSdk.csproj                             Percolator.PluginSdk/
COPY Percolator.Application/Percolator.Application.csproj                         Percolator.Application/
COPY Percolator.Apps.FileTransfer.Domain/Percolator.Apps.FileTransfer.Domain.csproj Percolator.Apps.FileTransfer.Domain/
COPY Percolator.Apps.FileTransfer/Percolator.Apps.FileTransfer.csproj             Percolator.Apps.FileTransfer/
COPY Percolator.Apps.Chat/Percolator.Apps.Chat.csproj                             Percolator.Apps.Chat/
COPY Percolator.Infrastructure/Percolator.Infrastructure.csproj                   Percolator.Infrastructure/
COPY Percolator.Infrastructure.Postgres/Percolator.Infrastructure.Postgres.csproj Percolator.Infrastructure.Postgres/
COPY Percolator.SourceGenerators/Percolator.SourceGenerators.csproj               Percolator.SourceGenerators/
RUN dotnet restore Percolator.Relay/Percolator.Relay.csproj --runtime linux-x64

# Full source — includes source/vendor/Signal.Interop (Signal.Interop.dll
# <Reference> + runtimes/** <Content> items that publish libsignal_shim.so).
COPY . .
RUN dotnet publish Percolator.Relay/Percolator.Relay.csproj \
      -c Release \
      -r linux-x64 \
      --self-contained \
      -o /app/publish

# -----------------------------------------------------------------------------
# runtime — runtime-deps (glibc), self-contained, non-root, read-only root fs
# -----------------------------------------------------------------------------
# Pinned 2026-02-25.

FROM mcr.microsoft.com/dotnet/runtime-deps:11.0@sha256:df0ffe61a018c67f82a4e12b9cf7197aa163ec5395e6ed8ecd9d4d6ac3dc3257 AS runtime

# The dotnet base images ship a non-root `app` user (uid 1654, $APP_UID).
# The blob root is the only durable writable path — compose mounts a named
# volume here plus a scratch tmpfs at /tmp; the rest of the root filesystem
# is run read-only (plan §3.6).
WORKDIR /app
RUN mkdir -p /var/lib/percolator-relay/blobs /secrets-out \
    && chown -R app:app /var/lib/percolator-relay /secrets-out
# /secrets-out is the provisioning mountpoint for `init --out`: a named
# secrets volume mounted there inherits app:app ownership on first mount, so
# the non-root binary can write the key material that `serve` later reads
# from the same volume at /run/secrets (ro).

COPY --from=build /app/publish .

# Env defaults for the two listener sockets — compose/overrides may replace
# them; the EXPOSE lines below mirror these values.
ENV PERCOLATOR_RELAY__TRANSPORT__BINDADDRESS=0.0.0.0 \
    PERCOLATOR_RELAY__TRANSPORT__PORT=5100 \
    PERCOLATOR_RELAY__STUN__PORT=3478

# Exactly two sockets (plan §3.6): gRPC transport TCP (TLS 1.3 / HTTP/2) and
# the UDP STUN binding responder. No HTTP/admin/metrics listener exists.
EXPOSE 5100/tcp
EXPOSE 3478/udp

USER app

LABEL org.opencontainers.image.title="Percolator Relay" \
      org.opencontainers.image.description="Standalone Linux relay/exchange host for the Percolator network" \
      org.opencontainers.image.source="https://github.com/percolator/percolator" \
      org.opencontainers.image.licenses="MIT"

# SIGTERM reaches the apphost and unwinds RelayShutdownWorkflow — explicit so
# `docker stop` never escalates to SIGKILL before the 30s grace period.
STOPSIGNAL SIGTERM

# Liveness = the transport listener accepting a local TCP connection. No
# procps/pgrep in runtime-deps; the healthcheck verb needs no extra packages.
HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD ["/app/Percolator.Relay", "healthcheck"]

# Core dumps are disabled by the orchestrator — docker-compose.yml sets
# `ulimits.core: 0` (ulimit -c 0). The image needs no core-dump config.
#
# The self-contained apphost binary name equals the csproj <AssemblyName>
# (Percolator.Relay).
ENTRYPOINT ["/app/Percolator.Relay"]
