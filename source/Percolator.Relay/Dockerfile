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
# TODO(pin): replace the sha256 below with the current sdk:11.0 manifest digest
#            at build time (see header). A zero digest can never resolve — that
#            is intentional fail-closed behaviour.
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:0000000000000000000000000000000000000000000000000000000000000000 AS build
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
# TODO(pin): replace the sha256 below with the current runtime-deps:11.0
#            manifest digest at build time (see header).
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0@sha256:0000000000000000000000000000000000000000000000000000000000000000 AS runtime

# The dotnet base images ship a non-root `app` user (uid 1654, $APP_UID).
# The blob root is the only durable writable path — compose mounts a named
# volume here plus a scratch tmpfs at /tmp; the rest of the root filesystem
# is run read-only (plan §3.6).
WORKDIR /app
RUN mkdir -p /var/lib/percolator-relay/blobs \
    && chown -R app:app /var/lib/percolator-relay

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

# Core dumps are disabled by the orchestrator — docker-compose.yml sets
# `ulimits.core: 0` (ulimit -c 0). The image needs no core-dump config.
#
# The self-contained apphost binary name equals the csproj <AssemblyName>
# (Percolator.Relay).
ENTRYPOINT ["/app/Percolator.Relay"]
